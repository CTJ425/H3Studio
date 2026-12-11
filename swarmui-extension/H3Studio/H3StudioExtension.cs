using System.Collections.Concurrent;
using Newtonsoft.Json.Linq;
using SwarmUI.Accounts;
using SwarmUI.Backends;
using SwarmUI.Builtin_ComfyUIBackend;
using SwarmUI.Core;
using SwarmUI.Text2Image;
using SwarmUI.Utils;
using SwarmUI.WebAPI;
using System.IO;
using System.Net.Http;

namespace H3Studio.Extensions;

/// <summary>H3 Studio PoC: a storyboard tab that renders one clip per shot, then joins the clips into one video.</summary>
public class H3StudioExtension : Extension
{
    /// <summary>Permission to join the user's own output videos into a storyboard video.</summary>
    public static PermInfo PermConcatVideos = Permissions.Register(new("h3studio_concat_videos", "[H3 Studio] Join Storyboard Videos", "Allows joining your own generated videos into one storyboard video with ffmpeg.", PermissionDefault.USER, Permissions.GroupUser));

    /// <summary>Permission to run server-side storyboard jobs.</summary>
    public static PermInfo PermStoryboard = Permissions.Register(new("h3studio_storyboard", "[H3 Studio] Run Storyboard Jobs", "Allows running server-side storyboard jobs that render and join many video clips.", PermissionDefault.USER, Permissions.GroupUser));

    public override void OnPreInit()
    {
        ScriptFiles.Add("Assets/h3studio.js");
        StyleSheetFiles.Add("Assets/h3studio.css");
    }

    /// <summary>Built-in fallback order for the H3 text encoder, used to create the editable list file. Swarm's own default is a 16 GB nvfp4 file it auto-downloads, which XPU cannot use.</summary>
    public static readonly string[] DefaultH3TextEncoders = ["Sakura-MiniMax-H3-TextEncoder-Uncensored-Q4_K_M-14.05GiB.gguf", "qwen3vl_32b_minimax_h3-Q4_K_M.gguf"];

    /// <summary>Editable list (one text-encoder file name per line, first available wins, '#' comments). Read on every H3 generation, so edits apply without a restart.</summary>
    public static string H3TextEncoderListFile => Path.GetFullPath(Utilities.CombinePathWithAbsolute(Environment.CurrentDirectory, Program.ServerSettings.Paths.DataPath, "H3Studio/h3-text-encoders.txt"));

    /// <summary>Returns the preferred H3 text encoder order from the list file, creating it with the defaults if missing.</summary>
    public static string[] PreferredH3TextEncoders()
    {
        string file = H3TextEncoderListFile;
        if (!File.Exists(file))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllLines(file, ["# H3 Studio: text encoder used for MiniMax-H3 / H3 Image when 'Qwen Model' is not set in the UI.",
                "# One file name per line (as listed under text_encoders/clip), first one that exists wins. Edits apply on the next generation.",
                "# Known working on B580: Sakura (uncensored, has vision tower) and qwen3vl_32b (official). ultra-heretic (llama.cpp format) does NOT load.",
                .. DefaultH3TextEncoders]);
        }
        return [.. File.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'))];
    }

    public override void OnInit()
    {
        ControlVideo.Register();
        API.RegisterAPICall(H3StudioConcatVideos, true, PermConcatVideos);
        API.RegisterAPICall(StoryboardRunner.H3StudioStoryboardStart, true, PermStoryboard);
        API.RegisterAPICall(StoryboardRunner.H3StudioStoryboardStatus, false, PermStoryboard);
        API.RegisterAPICall(StoryboardRunner.H3StudioStoryboardCancel, true, PermStoryboard);
        API.RegisterAPICall(StoryboardPlanner.H3StudioPlanStart, true, PermStoryboard);
        API.RegisterAPICall(StoryboardPlanner.H3StudioPlanStatus, false, PermStoryboard);
        API.RegisterAPICall(StoryboardPlanner.H3StudioPlanCancel, true, PermStoryboard);
        API.RegisterAPICall(StoryboardPlanner.H3StudioRewriteShot, true, PermStoryboard);
        API.RegisterAPICall(StoryboardPlanner.H3StudioCheckContinuity, true, PermStoryboard);
        API.RegisterAPICall(StoryboardPlanner.H3StudioComposePrompts, false, PermStoryboard);
        API.RegisterAPICall(StoryboardPlanner.H3StudioSaveStoryboard, true, PermStoryboard);
        API.RegisterAPICall(StoryboardPlanner.H3StudioListStoryboards, false, PermStoryboard);
        API.RegisterAPICall(StoryboardPlanner.H3StudioLlmModels, false, PermStoryboard);
        API.RegisterAPICall(StoryboardPlanner.H3StudioTranslate, true, PermStoryboard);
        API.RegisterAPICall(KeyframeGenerator.H3StudioKeyframesStart, true, PermStoryboard);
        API.RegisterAPICall(KeyframeGenerator.H3StudioKeyframesStatus, false, PermStoryboard);
        API.RegisterAPICall(KeyframeGenerator.H3StudioKeyframesCancel, true, PermStoryboard);
        API.RegisterAPICall(GenerateJobs.H3StudioEngines, false, PermStoryboard);
        API.RegisterAPICall(GenerateJobs.H3StudioGenerateStart, true, PermStoryboard);
        API.RegisterAPICall(GenerateJobs.H3StudioGenerateStatus, false, PermStoryboard);
        API.RegisterAPICall(GenerateJobs.H3StudioGenerateCancel, true, PermStoryboard);
        API.RegisterAPICall(GenerateJobs.H3StudioGenerateRemove, true, PermStoryboard);
        API.RegisterAPICall(SystemMonitor.H3StudioSystemStats, false, PermStoryboard);
        API.RegisterAPICall(RefStudio.H3StudioRefPrompt, true, PermStoryboard);
        API.RegisterAPICall(RefStudio.H3StudioRefDescribe, true, PermStoryboard);
        T2IEngine.PreGenerateEvent += DefaultH3TextEncoder;
        Logs.Init($"[H3 Studio] H3 text encoder order ({H3TextEncoderListFile}): {string.Join(", ", PreferredH3TextEncoders())}");
    }

    /// <summary>True if the model is MiniMax H3 (video) or MiniMax H3 Image.</summary>
    public static bool IsH3(T2IModel model)
    {
        return model?.ModelClass?.CompatClass?.ID?.StartsWith("minimax-h3") ?? false;
    }

    /// <summary>True if the model is any LTX-2 family model (LTX-2, 2.3, 2.5).</summary>
    public static bool IsLtx2(T2IModel model)
    {
        return model?.ModelClass?.ID?.StartsWith("lightricks-ltx-video-2") ?? false;
    }

    /// <summary>Local LTX-2.5 text encoder used when 'Gemma Model' is not set (Swarm's default is an int8 file it auto-downloads).</summary>
    public const string LtxDefaultTextEncoder = "gemma4_12b_ltx25_uncensored-Q4_K_M.gguf";

    /// <summary>Local LTX-2.5 video VAE used when 'VAE' is not set (Swarm's default is a file it auto-downloads).</summary>
    public const string LtxDefaultVideoVae = "ltx25_uncensored_video_vae.safetensors";

    /// <summary>Fills local defaults for an LTX-2.5 generation so Swarm never auto-downloads its encoder or VAEs; refuses (never downloads) if a required file is missing.
    /// The audio VAE has no parameter in Swarm, it is always loaded by its official file name, which is a hard link to our audio VAE (models/vae/LTX-2/).</summary>
    public static void PrepareLtx(T2IParamInput input)
    {
        T2IModel model = input.Get(T2IParamTypes.Model);
        input.TryGet(T2IParamTypes.VideoModel, out T2IModel videoModel);
        if (!IsLtx2(model) && !IsLtx2(videoModel))
        {
            return;
        }
        if (model?.ModelClass?.ID != "lightricks-ltx-video-2-5" && videoModel?.ModelClass?.ID != "lightricks-ltx-video-2-5")
        {
            throw new SwarmReadableErrorException("只設定了 LTX-2.5 的本機檔案；其他 LTX-2 版本會讓 SwarmUI 自動下載官方檔案，已攔下。");
        }
        if (input.TryGet(T2IParamTypes.GemmaModel, out T2IModel chosenGemma) && !chosenGemma.Name.ToLowerInvariant().Contains("gemma"))
        {
            throw new SwarmReadableErrorException($"LTX-2.5 的 Gemma Model 選到了非 Gemma 的編碼器（{chosenGemma.Name}）。請把 Gemma Model 關掉（自動用 {LtxDefaultTextEncoder}）或改選 Gemma 4 編碼器。");
        }
        if (!input.TryGet(T2IParamTypes.GemmaModel, out T2IModel _))
        {
            if (!Program.T2IModelSets["Clip"].Models.TryGetValue(LtxDefaultTextEncoder, out T2IModel encoder))
            {
                throw new SwarmReadableErrorException($"LTX-2.5 需要文字編碼器：請在 Advanced Model Addons 設定 Gemma Model，或放回 text_encoders/{LtxDefaultTextEncoder}。已攔下自動下載。");
            }
            input.Set(T2IParamTypes.GemmaModel, encoder);
            Logs.Info($"[H3 Studio] No Gemma Model set for LTX-2.5; using local '{LtxDefaultTextEncoder}'.");
        }
        if (!input.TryGet(T2IParamTypes.VAE, out T2IModel _))
        {
            if (!Program.T2IModelSets["VAE"].Models.TryGetValue(LtxDefaultVideoVae, out T2IModel vae))
            {
                throw new SwarmReadableErrorException($"LTX-2.5 需要影片 VAE：請設定 VAE 參數，或放回 vae/{LtxDefaultVideoVae}。已攔下自動下載。");
            }
            input.Set(T2IParamTypes.VAE, vae);
            Logs.Info($"[H3 Studio] No VAE set for LTX-2.5; using local '{LtxDefaultVideoVae}'.");
        }
        // Swarm's LTX-2 default tiled decode uses 2048px tiles, i.e. no spatial tiling: a 960x960x97 decode then OOMs on 12 GB.
        // Use the 512px tiles verified on this B580 unless the user set VAE tiling themselves.
        if (!input.TryGet(T2IParamTypes.VAETileSize, out int _))
        {
            input.Set(T2IParamTypes.VAETileSize, 512);
            input.Set(T2IParamTypes.VAETileOverlap, 64);
            input.Set(T2IParamTypes.VAETemporalTileSize, 64);
            input.Set(T2IParamTypes.VAETemporalTileOverlap, 16);
            Logs.Info("[H3 Studio] No VAE Tile Size set for LTX-2.5; using 512px tiles (64 frames) to fit 12 GB VRAM.");
        }
        string audioVae = CommonModels.Known["ltx2-5-audio-vae"].FileName;
        if (!Program.T2IModelSets["VAE"].Models.ContainsKey(audioVae))
        {
            throw new SwarmReadableErrorException($"LTX-2.5 的音訊 VAE 必須放在 vae/{audioVae}（SwarmUI 沒有參數可改）。請建立指向 ltx25_uncensored_audio_vae.safetensors 的硬連結。已攔下自動下載。");
        }
    }

    /// <summary>With an Init Image and creativity above 0, Swarm first runs an image-to-image pass with the main model; when that model is the H3 video model,
    /// that pass is a whole extra video render before the real image-to-video stage, and the second text encode then fails with UR_RESULT_ERROR_OUT_OF_RESOURCES.
    /// For FL2VA the init image is only the first frame, so force creativity 0 (no extra pass). An H3 Image main model (edit, then animate) is left alone.</summary>
    public static void SkipH3VideoInitPass(T2IParamInput input)
    {
        T2IModel model = input.Get(T2IParamTypes.Model);
        if (model?.ModelClass?.CompatClass?.ID != "minimax-h3" || !input.TryGet(T2IParamTypes.InitImage, out _))
        {
            return;
        }
        double creativity = input.Get(T2IParamTypes.InitImageCreativity, 0.6);
        if (creativity > 0)
        {
            input.Set(T2IParamTypes.InitImageCreativity, 0.0);
            Logs.Info($"[H3 Studio] H3 video model with an Init Image: creativity {creativity} -> 0, so the first frame is used as-is instead of rendering an extra video pass.");
        }
    }

    /// <summary>Last ComfyUI boot ID seen per backend address (served by the h3_watchdog custom node).</summary>
    public static readonly ConcurrentDictionary<string, string> ComfyBootIds = new();

    /// <summary>Swarm reuses ComfyUI websockets; after ComfyUI restarts (e.g. the watchdog exiting on an XPU error) they still look open but are dead,
    /// so the next generation fails. When a backend's boot ID changed, drop its sockets so a fresh one is opened.</summary>
    public static void ReconnectIfComfyRestarted()
    {
        foreach (ComfyUIAPIAbstractBackend backend in Program.Backends.RunningBackendsOfType<ComfyUIAPIAbstractBackend>())
        {
            string address = backend.APIAddress;
            try
            {
                using CancellationTokenSource cancel = Utilities.TimedCancel(TimeSpan.FromSeconds(3));
                string body = Utilities.UtilWebClient.GetStringAsync($"{address}/h3studio/boot", cancel.Token).Result;
                string bootId = $"{JObject.Parse(body)["boot_id"]}";
                if (ComfyBootIds.TryGetValue(address, out string previous) && previous != bootId)
                {
                    Logs.Warning($"[H3 Studio] ComfyUI at {address} restarted since the last generation; dropping stale websockets.");
                    backend.ClearSockets().Wait();
                }
                ComfyBootIds[address] = bootId;
            }
            catch (Exception ex)
            {
                Logs.Verbose($"[H3 Studio] Could not read ComfyUI boot ID from {address}: {ex.Message}");
            }
        }
    }

    /// <summary>Model family (compat class IDs) of the last generation, to detect a switch between H3 / H3 Image / LTX.</summary>
    public static string LastModelFamily;

    /// <summary>Repeatedly loading and unloading these 20-30 GB model sets degrades the XPU (Level Zero) state of the ComfyUI process until it fails
    /// with UR_RESULT_ERROR_OUT_OF_RESOURCES; unloading models does not undo it (verified: H3 Image -> /free -> LTX still failed).
    /// So on a model family switch, restart ComfyUI into a fresh process (h3_watchdog, ~40 s; the models reload anyway).
    /// Falls back to unloading models if the restart is refused (busy) or unavailable.</summary>
    public static void FreeVramOnFamilySwitch(T2IParamInput input)
    {
        T2IModel model = input.Get(T2IParamTypes.Model);
        T2IModel videoModel = input.Get(T2IParamTypes.VideoModel, null);
        string family = string.Join("+", new[] { model?.ModelClass?.CompatClass?.ID, videoModel?.ModelClass?.CompatClass?.ID }.Where(id => id is not null).Distinct().Order());
        string previous = Interlocked.Exchange(ref LastModelFamily, family);
        if (previous is null || previous == family)
        {
            return;
        }
        foreach (ComfyUIAPIAbstractBackend backend in Program.Backends.RunningBackendsOfType<ComfyUIAPIAbstractBackend>())
        {
            ComfyPhase.Set("restart", "切換模型種類：重新啟動 ComfyUI");
            if (RestartComfy(backend))
            {
                Logs.Info($"[H3 Studio] Model family changed ({previous} -> {family}); restarted ComfyUI at {backend.APIAddress} into a fresh process.");
                continue;
            }
            Logs.Info($"[H3 Studio] Model family changed ({previous} -> {family}); ComfyUI restart unavailable, unloading models instead.");
            try
            {
                backend.FreeMemory(true).Wait();
            }
            catch (Exception ex)
            {
                Logs.Warning($"[H3 Studio] Freeing VRAM failed: {ex.Message}");
            }
        }
    }

    /// <summary>Asks the h3_watchdog node to restart ComfyUI, waits for the new process (new boot ID), then drops stale websockets. False if refused or failed.</summary>
    public static bool RestartComfy(ComfyUIAPIAbstractBackend backend)
    {
        string address = backend.APIAddress;
        try
        {
            using CancellationTokenSource cancel = Utilities.TimedCancel(TimeSpan.FromSeconds(5));
            HttpResponseMessage response = Utilities.UtilWebClient.PostAsync($"{address}/h3studio/restart", new StringContent("{}"), cancel.Token).Result;
            if (!response.IsSuccessStatusCode)
            {
                Logs.Info($"[H3 Studio] ComfyUI restart refused ({(int)response.StatusCode}): {response.Content.ReadAsStringAsync().Result}");
                return false;
            }
            string oldBoot = $"{JObject.Parse(response.Content.ReadAsStringAsync().Result)["boot_id"]}";
            long deadline = Environment.TickCount64 + 180_000;
            while (Environment.TickCount64 < deadline)
            {
                Thread.Sleep(2000);
                try
                {
                    using CancellationTokenSource poll = Utilities.TimedCancel(TimeSpan.FromSeconds(3));
                    string bootId = $"{JObject.Parse(Utilities.UtilWebClient.GetStringAsync($"{address}/h3studio/boot", poll.Token).Result)["boot_id"]}";
                    if (bootId != oldBoot)
                    {
                        backend.ClearSockets().Wait();
                        ComfyBootIds[address] = bootId;
                        return true;
                    }
                }
                catch (Exception)
                {
                    // Still restarting.
                }
            }
            Logs.Warning($"[H3 Studio] ComfyUI at {address} did not come back within 3 minutes after restart.");
            return false;
        }
        catch (Exception ex)
        {
            Logs.Verbose($"[H3 Studio] ComfyUI restart unavailable at {address}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Model family of a LoRA: Swarm's detected compat class, else a guess from the file name (some H3 LoRAs carry no architecture metadata). Null if unknown.</summary>
    public static string LoraFamily(string name)
    {
        IDictionary<string, T2IModel> loras = Program.T2IModelSets["LoRA"].Models;
        if ((loras.TryGetValue(name, out T2IModel lora) || loras.TryGetValue($"{name}.safetensors", out lora)) && lora?.ModelClass?.CompatClass?.ID is string id)
        {
            return id;
        }
        string low = name.ToLowerInvariant();
        if (low.Contains("ltx"))
        {
            return "lightricks-ltx-video-2";
        }
        if (low.Contains("mmh3") || low.Contains("h3"))
        {
            return "minimax-h3";
        }
        return null;
    }

    /// <summary>Swarm presets append LoRAs to the current list, so switching between the H3 / H3 Image / LTX presets stacks the wrong LoRAs.
    /// Drop duplicate LoRAs and LoRAs of a known family that does not match the model(s) being run; unknown LoRAs are kept.</summary>
    public static void FilterLoras(T2IParamInput input)
    {
        if (!input.TryGet(T2IParamTypes.Loras, out List<string> names) || names.Count == 0)
        {
            return;
        }
        HashSet<string> families = [];
        foreach (T2IModel m in new[] { input.Get(T2IParamTypes.Model), input.Get(T2IParamTypes.VideoModel, null) })
        {
            if (m?.ModelClass?.CompatClass?.ID is string id)
            {
                families.Add(id);
            }
        }
        if (families.Count == 0)
        {
            return;
        }
        List<int> keep = [];
        HashSet<string> seen = [];
        List<string> dropped = [];
        for (int i = 0; i < names.Count; i++)
        {
            string family = LoraFamily(names[i]);
            if (!seen.Add(names[i]) || (family is not null && !families.Contains(family)))
            {
                dropped.Add(names[i]);
                continue;
            }
            keep.Add(i);
        }
        if (dropped.Count == 0)
        {
            return;
        }
        static List<string> pick(List<string> list, List<int> idx) => [.. idx.Where(i => i < list.Count).Select(i => list[i])];
        input.Set(T2IParamTypes.Loras, pick(names, keep));
        foreach (T2IRegisteredParam<List<string>> param in new[] { T2IParamTypes.LoraWeights, T2IParamTypes.LoraTencWeights, T2IParamTypes.LoraSectionConfinement })
        {
            if (input.TryGet(param, out List<string> vals))
            {
                input.Set(param, pick(vals, keep));
            }
        }
        Logs.Info($"[H3 Studio] Dropped LoRAs that are duplicates or for another model family ({string.Join(", ", families)}): {string.Join(", ", dropped)}");
    }

    /// <summary>When an H3 generation has no Qwen Model chosen, fill in a local GGUF text encoder instead of letting Swarm download the nvfp4 one.</summary>
    public static void DefaultH3TextEncoder(T2IEngine.PreGenerationEventParams evt)
    {
        T2IParamInput input = evt.UserInput;
        ComfyPhase.Attach(input);
        SkipH3VideoInitPass(input);
        ReconnectIfComfyRestarted();
        FreeVramOnFamilySwitch(input);
        FilterLoras(input);
        PrepareLtx(input);
        bool usesH3 = IsH3(input.Get(T2IParamTypes.Model)) || (input.TryGet(T2IParamTypes.VideoModel, out T2IModel videoModel) && IsH3(videoModel));
        if (!usesH3)
        {
            return;
        }
        if (input.TryGet(T2IParamTypes.QwenModel, out T2IModel chosen))
        {
            string low = chosen.Name.ToLowerInvariant();
            if (low.Contains("gemma") || low.Contains("ltx"))
            {
                throw new SwarmReadableErrorException($"MiniMax-H3 的 Qwen Model 選到了 LTX 用的 Gemma 編碼器（{chosen.Name}），兩者不相容（會出現 6144 vs 5120 矩陣錯誤）。請到 Advanced Model Addons 把 Qwen Model 關掉（自動用 Sakura），或改選 Sakura / qwen3vl_32b。");
            }
            return;
        }
        IDictionary<string, T2IModel> clips = Program.T2IModelSets["Clip"].Models;
        string[] preferred = PreferredH3TextEncoders();
        foreach (string name in preferred)
        {
            if (clips.TryGetValue(name, out T2IModel encoder))
            {
                input.Set(T2IParamTypes.QwenModel, encoder);
                Logs.Info($"[H3 Studio] No Qwen Model set for an H3 generation; using local '{name}' instead of downloading the nvfp4 encoder.");
                return;
            }
        }
        throw new SwarmReadableErrorException($"MiniMax-H3 needs a text encoder: set 'Qwen Model' (Advanced Model Addons), or list an existing encoder in {H3TextEncoderListFile} (now: {string.Join(", ", preferred)}). Refusing to auto-download the 16 GB nvfp4 encoder, which this Intel GPU cannot run.");
    }

    /// <summary>Resolves a 'View/{user}/...' output URL to an absolute file inside the user's own output folder, or null if it is not one.</summary>
    public static string ResolveOwnOutput(Session session, string viewUrl, string userRoot)
    {
        string prefix = $"View/{session.User.UserID}/";
        if (viewUrl is null || !viewUrl.StartsWith(prefix))
        {
            return null;
        }
        string relative = Uri.UnescapeDataString(viewUrl[prefix.Length..]);
        string full = Path.GetFullPath(Path.Combine(userRoot, relative));
        if (!full.StartsWith(userRoot + Path.DirectorySeparatorChar) || !full.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
        {
            return null;
        }
        return full;
    }

    [API.APIDescription("Joins the user's own generated mp4 clips, in order, into one storyboard video (stream copy, so the clips must share codec settings).", "\"video\": \"View/<user>/h3studio/storyboard_<time>.mp4\"")]
    public static async Task<JObject> H3StudioConcatVideos(Session session,
        [API.APIParameter("Output URLs of the clips in play order, as returned by generation (View/<user>/...mp4).")] string[] files)
    {
        if (files is null || files.Length < 2)
        {
            return new JObject() { ["error"] = "Need at least two clips to join." };
        }
        string userRoot = Path.GetFullPath(Utilities.CombinePathWithAbsolute(Environment.CurrentDirectory, session.User.OutputDirectory));
        List<string> clips = [];
        foreach (string file in files)
        {
            string full = ResolveOwnOutput(session, file, userRoot);
            if (full is null)
            {
                return new JObject() { ["error"] = $"Not one of your generated mp4 files: {file}" };
            }
            clips.Add(full);
        }
        (string video, string error) = await ConcatClipFiles(session, clips, "storyboard");
        return error is null ? new JObject() { ["video"] = video } : new JObject() { ["error"] = error };
    }

    /// <summary>Joins mp4 files (absolute paths inside the user's output folder) with ffmpeg stream copy into Output/{user}/h3studio/{prefix}_{time}.mp4. Returns the View URL, or an error.</summary>
    public static async Task<(string video, string error)> ConcatClipFiles(Session session, List<string> clips, string prefix)
    {
        string userRoot = Path.GetFullPath(Utilities.CombinePathWithAbsolute(Environment.CurrentDirectory, session.User.OutputDirectory));
        string outDir = Path.Combine(userRoot, "h3studio");
        Directory.CreateDirectory(outDir);
        string name = $"{prefix}_{DateTimeOffset.Now:yyyyMMdd-HHmmss}.mp4";
        string listFile = Path.Combine(outDir, $"{name}.txt");
        await File.WriteAllLinesAsync(listFile, clips.Select(c => $"file '{c.Replace("'", "'\\''")}'"));
        int exitCode = -1;
        string log = await Utilities.QuickRunProcess(Utilities.FfmegLocation.Value, ["-y", "-hide_banner", "-loglevel", "error", "-f", "concat", "-safe", "0", "-i", listFile, "-c", "copy", Path.Combine(outDir, name)], setExitCode: c => exitCode = c);
        File.Delete(listFile);
        if (exitCode != 0)
        {
            Logs.Error($"[H3 Studio] ffmpeg concat failed ({exitCode}): {log}");
            return (null, $"ffmpeg failed: {log}");
        }
        Logs.Info($"[H3 Studio] Joined {clips.Count} clips into {name}");
        return ($"View/{session.User.UserID}/h3studio/{name}", null);
    }
}
