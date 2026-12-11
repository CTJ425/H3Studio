using System.Collections.Concurrent;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SwarmUI.Accounts;
using SwarmUI.Core;
using SwarmUI.Utils;
using SwarmUI.WebAPI;
using System.IO;

namespace H3Studio.Extensions;

/// <summary>Single generations for the H3 Studio "生圖" and "生影片" pages: one prompt, N images or one clip, run on the server in the shared GPU queue
/// (so they survive a closed browser), saved as JSON next to the storyboard jobs. SwarmUI is only the engine here.</summary>
public static class GenerateJobs
{
    /// <summary>A generation engine the pages can pick. Add an entry here (and a preset in the page) to offer another model family, eg LTX-2.5 video.</summary>
    public class Engine
    {
        public string ID;
        /// <summary>image or video</summary>
        public string Kind;
        public string Label;
        /// <summary>Settings used for anything the request leaves out.</summary>
        public JObject Defaults;
        /// <summary>Can take a start image (video) or a reference image (image).</summary>
        public bool TakesImage;
        /// <summary>Video only: can also take an end image (first-last frame).</summary>
        public bool TakesEndImage;
    }

    public static readonly Dictionary<string, Engine> Engines = new()
    {
        ["h3-image"] = new()
        {
            ID = "h3-image",
            Kind = "image",
            Label = "MiniMax H3-Image",
            Defaults = KeyframeGenerator.DefaultParams(),
            TakesImage = true
        },
        ["h3-video"] = new()
        {
            ID = "h3-video",
            Kind = "video",
            Label = "MiniMax-H3（FL2VA）",
            Defaults = new JObject()
            {
                ["model"] = "minimax_h3_fl2va_pruned-Q4_K.gguf",
                ["loras"] = "minimax_h3_fl2v_turbo_4step_v1.0_768p_comfyui_bf16",
                ["loraweights"] = "1",
                ["vae"] = "minimax_h3_video_vae_fp16",
                ["steps"] = 4,
                ["cfgscale"] = 1,
                ["sampler"] = "res_multistep",
                ["scheduler"] = "simple",
                ["videofps"] = 24,
                ["width"] = 640,
                ["height"] = 352
            },
            TakesImage = true,
            TakesEndImage = true
        },
        [RefStudio.EngineID] = new()
        {
            ID = RefStudio.EngineID,
            Kind = "video",
            Label = "MiniMax-H3（Ref2VA 參考生成）",
            Defaults = RefStudio.DefaultParams()
        },
        // ["ltx25"] = new() { ID = "ltx25", Kind = "video", Label = "LTX-2.5", Defaults = ..., TakesImage = true } — H3StudioExtension.PrepareLtx already fills its local encoder and VAEs.
    };

    /// <summary>Parameters a request may not set directly: images and frame counts are built from the request's own fields, presets would override everything.</summary>
    static readonly string[] Reserved = ["session_id", "prompt", "images", "initimage", "initimagecreativity", "videoendimage", "promptimages", "presets", "text2videoframes", "videomodel", "videoframes", "videosteps", "videocfg", "videoresolution"];

    public const int MaxImages = 8;
    public const double MaxSeconds = 20;

    public class Job
    {
        public string ID;
        public string Kind;
        public string Engine;
        public string Title;
        public string Prompt;
        public string UserID;
        public string State = "queued";
        /// <summary>Images to make (image jobs).</summary>
        public int Count = 1;
        /// <summary>Clip length (video jobs).</summary>
        public double Seconds;
        /// <summary>The settings used (no images), so the page can show them and run the same again.</summary>
        public JObject Params;
        public bool HasImage;
        public bool HasEndImage;
        /// <summary>Output View URLs in order.</summary>
        public List<string> Outputs = [];
        /// <summary>Seconds each output took.</summary>
        public List<double> Durations = [];
        public string Error;
        public List<string> Log = [];
        public DateTimeOffset Created = DateTimeOffset.Now;
        public DateTimeOffset? Started;
        public DateTimeOffset? Finished;

        /// <summary>Ref2VA jobs: mode and what was given ({mode, pictures, has_video, has_audio, keep_sound, join}); the media itself is not saved here.</summary>
        public JObject Ref;

        [JsonIgnore] public List<string> RefImages;
        [JsonIgnore] public string RefVideo;
        [JsonIgnore] public string RefAudio;
        [JsonIgnore] public string SourceWav;
        [JsonIgnore] public string SourceFull;
        [JsonIgnore] public string Image;
        [JsonIgnore] public string EndImage;
        /// <summary>Fun ControlNet: {type, strength} when a control video steers this clip; the video itself is not saved here.</summary>
        public JObject Control;
        [JsonIgnore] public string ControlVideo;
        [JsonIgnore] public Session Session;
        [JsonIgnore] public CancellationTokenSource Cancel = new();
    }

    public static readonly ConcurrentDictionary<string, Job> Jobs = new();
    static readonly ConcurrentDictionary<string, bool> LoadedUsers = new();

    public static string JobsDir(Session session) => Path.Combine(Path.GetFullPath(Utilities.CombinePathWithAbsolute(Environment.CurrentDirectory, session.User.OutputDirectory)), "h3studio", "generate");

    static void Save(Job job)
    {
        lock (job)
        {
            Directory.CreateDirectory(JobsDir(job.Session));
            File.WriteAllText(Path.Combine(JobsDir(job.Session), $"{job.ID}.json"), JsonConvert.SerializeObject(job, Formatting.Indented));
        }
    }

    static void AddLog(Job job, string message)
    {
        Logs.Info($"[H3 Generate {job.ID}] {message}");
        lock (job)
        {
            job.Log.Add($"{DateTimeOffset.Now:HH:mm:ss} {message}");
        }
        Save(job);
    }

    /// <summary>The request for output i of the job.</summary>
    static JObject Input(Job job, int index)
    {
        JObject raw = (JObject)job.Params.DeepClone();
        raw["prompt"] = job.Prompt;
        raw["aspectratio"] = "Custom";
        if (raw["seed"]?.Value<long>() is long seed && seed >= 0)
        {
            raw["seed"] = seed + index;
        }
        if (job.Kind == "image")
        {
            if (job.Image is not null)
            {
                raw["promptimages"] = job.Image;
            }
            return raw;
        }
        if (job.Engine == RefStudio.EngineID)
        {
            raw["text2videoframes"] = RefStudio.Frames(job.Seconds);
            if (job.RefImages?.Count > 0)
            {
                raw["promptimages"] = string.Join("|", job.RefImages);
            }
            if (job.RefVideo is not null)
            {
                raw["promptvideos"] = job.RefVideo;
            }
            if (job.RefAudio is not null)
            {
                raw["promptaudios"] = job.RefAudio;
            }
            return raw;
        }
        if (job.ControlVideo is not null)
        {
            raw["h3controlvideo"] = job.ControlVideo;
            raw["h3controltype"] = $"{job.Control["type"]}";
            raw["h3controlstrength"] = job.Control["strength"];
            if (job.Control["box"] is not null)
            {
                raw["h3controlbox"] = job.Control["box"];
            }
        }
        int frames = StoryboardPlanner.FramesFor(job.Seconds, raw["videofps"]?.Value<int>() ?? 24);
        if (job.Image is null)
        {
            raw["text2videoframes"] = frames;
            return raw;
        }
        // From a start image (and optionally to an end image): the image-to-video path, same settings as the storyboard's FL2VA shots.
        raw["initimage"] = job.Image;
        raw["initimagecreativity"] = 0;
        raw["videomodel"] = raw["model"];
        raw["videoframes"] = frames;
        raw["videosteps"] = raw["steps"];
        raw["videocfg"] = raw["cfgscale"];
        raw["videoresolution"] = "Image";
        if (job.EndImage is not null)
        {
            raw["videoendimage"] = job.EndImage;
        }
        return raw;
    }

    static async Task Run(Job job)
    {
        IDisposable gpu = null;
        string userRoot = Path.GetFullPath(Utilities.CombinePathWithAbsolute(Environment.CurrentDirectory, job.Session.User.OutputDirectory));
        int total = job.Kind == "image" ? job.Count : 1;
        try
        {
            gpu = await GpuQueue.Enter(job.ID, job.Kind, job.Title, job.UserID, job.Cancel.Token);
            job.State = "running";
            job.Started = DateTimeOffset.Now;
            AddLog(job, $"Started: {total} {(job.Kind == "image" ? "image(s)" : $"clip of {job.Seconds:0.#}s")} with {job.Params["model"]}.");
            for (int i = 0; i < total; i++)
            {
                string url = null;
                for (int attempt = 1; attempt <= StoryboardRunner.ShotAttempts && url is null; attempt++)
                {
                    job.Cancel.Token.ThrowIfCancellationRequested();
                    DateTimeOffset start = DateTimeOffset.Now;
                    JObject result = await GpuQueue.Generate(job.ID, job.Session, Input(job, i), i, total);
                    url = (result["images"] as JArray)?.Select(t => $"{t}").FirstOrDefault(u => job.Kind == "video" ? u.EndsWith(".mp4") : !u.EndsWith(".mp4"));
                    if (url is null)
                    {
                        AddLog(job, $"Output {i + 1} attempt {attempt} failed: {result["error"] ?? result}");
                        await Task.Delay(TimeSpan.FromSeconds(20), job.Cancel.Token); // let the watchdog-restarted ComfyUI come back
                        continue;
                    }
                    // Swarm can answer before the file is fully written.
                    for (int wait = 0; wait < 120; wait++)
                    {
                        bool ready = job.Kind == "video" ? H3StudioExtension.ResolveOwnOutput(job.Session, url, userRoot) is not null : KeyframeGenerator.ResolveOwnImage(job.Session, url) is not null;
                        if (ready)
                        {
                            break;
                        }
                        await Task.Delay(500, job.Cancel.Token);
                    }
                    double seconds = (DateTimeOffset.Now - start).TotalSeconds;
                    string joined = null;
                    if (job.Engine == RefStudio.EngineID)
                    {
                        if (job.Ref?["keep_sound"]?.Value<bool>() == true && job.SourceWav is not null)
                        {
                            url = await RefStudio.WithSourceSound(job.Session, url, job.SourceWav, userRoot);
                            AddLog(job, "Put the source video's sound back on the clip.");
                        }
                        if (job.Ref?["join"]?.Value<bool>() == true && job.SourceFull is not null)
                        {
                            joined = await RefStudio.JoinContinuation(job.Session, job.SourceFull, url, userRoot, job.ID, job.Params["width"].Value<int>(), job.Params["height"].Value<int>());
                            AddLog(job, joined is null ? "Could not join the source and the continuation." : "Joined the source video and the continuation.");
                        }
                    }
                    lock (job)
                    {
                        job.Outputs.Add(url);
                        job.Durations.Add(Math.Round(seconds, 1));
                        if (joined is not null)
                        {
                            // Only an ffmpeg join: no generation time of its own.
                            job.Outputs.Add(joined);
                            job.Durations.Add(0);
                        }
                    }
                    AddLog(job, $"Output {i + 1}/{total} done in {seconds:0}s.");
                }
                if (url is null)
                {
                    throw new InvalidOperationException($"Output {i + 1} failed {StoryboardRunner.ShotAttempts} times.");
                }
            }
            job.State = "done";
            AddLog(job, "Finished.");
        }
        catch (OperationCanceledException)
        {
            job.State = "cancelled";
            AddLog(job, job.Outputs.Count > 0 ? $"Cancelled after {job.Outputs.Count} output(s)." : "Cancelled.");
        }
        catch (Exception ex)
        {
            job.State = "failed";
            job.Error = ex.Message;
            AddLog(job, $"Failed: {ex.Message}");
        }
        finally
        {
            job.Finished = DateTimeOffset.Now;
            job.Image = null;
            job.EndImage = null;
            job.RefImages = null;
            job.RefVideo = null;
            job.RefAudio = null;
            job.ControlVideo = null;
            Save(job);
            gpu?.Dispose();
        }
    }

    [API.APIDescription("Lists the generation engines the H3 Studio pages can use (kind image or video, default settings).", "\"engines\": [...]")]
    public static async Task<JObject> H3StudioEngines(Session session)
    {
        return new JObject() { ["engines"] = JArray.FromObject(Engines.Values) };
    }

    [API.APIDescription("Starts a single generation on the server (images or one clip), queued on the shared GPU. Poll H3StudioGenerateStatus.", "\"job_id\": \"...\", \"position\": 0")]
    public static async Task<JObject> H3StudioGenerateStart(Session session,
        [API.APIParameter("Body: engine (h3-image or h3-video), prompt, params (settings over the engine defaults: model, loras, loraweights, vae, qwenmodel, steps, cfgscale, sampler, scheduler, width, height, seed, videofps), count (images, 1-8), seconds (video, 1-20), image (optional data URL or your own image View URL: reference for images, start frame for video), end_image (optional, video: last frame), title (optional).")] JObject raw)
    {
        if (!Engines.TryGetValue($"{raw["engine"]}", out Engine engine))
        {
            return new JObject() { ["error"] = $"Unknown engine '{raw["engine"]}'. Known: {string.Join(", ", Engines.Keys)}." };
        }
        string prompt = $"{raw["prompt"]}".Trim();
        if (prompt.Length == 0 && engine.ID != RefStudio.EngineID)
        {
            return new JObject() { ["error"] = "prompt is required." };
        }
        JObject param = (JObject)engine.Defaults.DeepClone();
        if (raw["params"] is JObject given)
        {
            foreach (JProperty prop in given.Properties().Where(p => p.Value.Type != JTokenType.Null && $"{p.Value}" != ""))
            {
                param[prop.Name] = prop.Value;
            }
        }
        foreach (string key in Reserved)
        {
            param.Remove(key);
        }
        int width = param["width"]?.Value<int>() ?? 0, height = param["height"]?.Value<int>() ?? 0;
        if (width < 64 || height < 64 || width > 2048 || height > 2048)
        {
            return new JObject() { ["error"] = "width and height must be 64-2048." };
        }
        Job job = new()
        {
            ID = $"{DateTimeOffset.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}",
            Kind = engine.Kind,
            Engine = engine.ID,
            Prompt = prompt,
            UserID = session.User.UserID,
            Params = param,
            Session = session
        };
        string Short(string text) => text.Length > 40 ? text[..40] + "…" : text;
        job.Title = $"{raw["title"]}".Trim() is { Length: > 0 } title ? title : Short(prompt);
        if (engine.Kind == "image")
        {
            job.Count = Math.Clamp(raw["count"]?.Value<int>() ?? 1, 1, MaxImages);
        }
        else
        {
            job.Seconds = raw["seconds"]?.Value<double>() ?? 6;
            if (job.Seconds < 1 || job.Seconds > MaxSeconds)
            {
                return new JObject() { ["error"] = $"seconds must be 1-{MaxSeconds}." };
            }
        }
        if (engine.ID == RefStudio.EngineID)
        {
            if (job.Seconds > 10)
            {
                return new JObject() { ["error"] = "Ref2VA clips are at most 10 seconds on this GPU." };
            }
            string refError = await PrepareRef(session, job, raw, given: raw["params"] as JObject);
            if (refError is not null)
            {
                return new JObject() { ["error"] = refError };
            }
            if (job.Title.Length == 0)
            {
                job.Title = RefStudio.Modes[$"{raw["ref"]["mode"]}"].Label;
            }
            Jobs[job.ID] = job;
            Save(job);
            _ = Utilities.RunCheckedTask(() => Run(job));
            await Task.Delay(50);
            return new JObject() { ["job_id"] = job.ID, ["position"] = GpuQueue.Position(job.ID) };
        }
        string image = $"{raw["image"]}".Trim(), end = $"{raw["end_image"]}".Trim();
        if (image.Length > 0)
        {
            if (!engine.TakesImage)
            {
                return new JObject() { ["error"] = $"{engine.Label} does not take an image." };
            }
            // Video: the clip size follows the start image, so it is scaled to the requested size. Image: a 640-wide copy carries the identity (a larger one runs the text encoder out of memory on 12 GB).
            job.Image = engine.Kind == "video" ? await KeyframeGenerator.PrepareImage(session, image, width, height) : await KeyframeGenerator.PrepareImage(session, image, 640, 0);
            if (job.Image is null)
            {
                return new JObject() { ["error"] = "image must be an image data URL or one of your own images." };
            }
        }
        if (end.Length > 0)
        {
            if (!engine.TakesEndImage || job.Image is null)
            {
                return new JObject() { ["error"] = "end_image needs a video engine that takes one, and a start image." };
            }
            job.EndImage = await KeyframeGenerator.PrepareImage(session, end, width, height);
            if (job.EndImage is null)
            {
                return new JObject() { ["error"] = "end_image must be an image data URL or one of your own images." };
            }
        }
        if (raw["control"] is JObject control && $"{control["video"]}".Trim() is { Length: > 0 } controlVideo)
        {
            if (engine.Kind != "video" || !engine.ID.StartsWith("h3"))
            {
                return new JObject() { ["error"] = "A control video works with the MiniMax-H3 video engine only." };
            }
            string type = $"{control["type"]}" is "pose" or "inpaint" or "inpaint_canny" ? $"{control["type"]}" : "canny";
            double strength = Math.Clamp(control["strength"]?.Value<double>() ?? 1, 0, 2);
            // Same 24 fps, size and frame grid as the clip, so every control frame lines up with a generated one.
            (RefStudio.Source source, string error) = await RefStudio.PrepareVideo(session, controlVideo, job.ID + "_control", job.Seconds, control["start"]?.Value<double>() ?? 0, false, width, height);
            if (error is not null)
            {
                return new JObject() { ["error"] = error };
            }
            // Never longer than the control clip (on the 17k+5 frame grid): every generated frame needs a control frame.
            int controlFrames = 22;
            while (controlFrames + 17 <= source.Seconds * 24 + 0.5)
            {
                controlFrames += 17;
            }
            job.Seconds = Math.Min(job.Seconds, controlFrames / 24.0);
            job.ControlVideo = source.ClipDataUrl;
            job.Control = new JObject() { ["type"] = type, ["strength"] = strength };
            if (type.StartsWith("inpaint"))
            {
                double[] box = ControlVideo.ParseBox($"{control["box"]}");
                job.Control["box"] = string.Join(",", box.Select(v => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));
            }
        }
        job.HasImage = job.Image is not null;
        job.HasEndImage = job.EndImage is not null;
        Jobs[job.ID] = job;
        Save(job);
        _ = Utilities.RunCheckedTask(() => Run(job));
        await Task.Delay(50); // lets the job join the queue, so the position below is real
        return new JObject() { ["job_id"] = job.ID, ["position"] = GpuQueue.Position(job.ID) };
    }

    /// <summary>Ref2VA request -> job: the mode's LoRAs unless the request set its own, pictures, the cut source video and its sound, the voice clip.</summary>
    static async Task<string> PrepareRef(Session session, Job job, JObject raw, JObject given)
    {
        if (raw["ref"] is not JObject spec || !RefStudio.Modes.TryGetValue($"{spec["mode"]}", out RefStudio.ModeInfo mode))
        {
            return $"ref.mode must be one of: {string.Join(", ", RefStudio.Modes.Keys)}.";
        }
        if (given?["loras"] is null)
        {
            foreach (JProperty p in RefStudio.ModeParams(mode.ID).Properties().Where(p => p.Name is "loras" or "loraweights" or "steps"))
            {
                job.Params[p.Name] = p.Value;
            }
        }
        if ($"{job.Params["loras"]}" is "none" or "")
        {
            job.Params.Remove("loras");
            job.Params.Remove("loraweights");
        }
        int width = job.Params["width"].Value<int>(), height = job.Params["height"].Value<int>();
        JArray pictures = spec["pictures"] as JArray ?? [];
        if (pictures.Count > 9)
        {
            return "At most 9 pictures.";
        }
        job.RefImages = [];
        foreach (JToken picture in pictures)
        {
            // Long edge ~1024: enough for identity; every picture rides through every step, so bigger only costs time and memory.
            string prepared = await KeyframeGenerator.PrepareImage(session, $"{picture["image"]}", 1024, 0);
            if (prepared is null)
            {
                return "Each picture must be an image data URL or one of your own images.";
            }
            job.RefImages.Add(prepared);
        }
        if (mode.NeedsPicture && job.RefImages.Count == 0)
        {
            return $"{mode.Label} needs at least one picture.";
        }
        string video = $"{spec["video"]}".Trim();
        double start = spec["start"]?.Value<double>() ?? 0;
        if (video.Length > 0 && mode.TakesVideo)
        {
            (RefStudio.Source source, string error) = await RefStudio.PrepareVideo(session, video, job.ID, mode.ID == "extend" ? Math.Min(5, job.Seconds) : job.Seconds, start, mode.ID == "extend", width, height);
            if (error is not null)
            {
                return error;
            }
            job.RefVideo = source.ClipDataUrl;
            job.SourceWav = source.WavPath;
            job.SourceFull = source.FullPath;
            if (mode.ID is "swap" or "motion")
            {
                // The result follows the source: never ask for more than it has (the 17k+5 frame grid, rounded down).
                int frames = 22;
                while (frames + 17 <= source.Seconds * 24 + 0.5)
                {
                    frames += 17;
                }
                job.Seconds = Math.Min(job.Seconds, frames / 24.0);
            }
            // Swap: the source sound goes in as <Audio 1> so the mouth follows it.
            if (mode.ID == "swap" && source.WavDataUrl is not null && spec["use_sound"]?.Value<bool>() != false)
            {
                job.RefAudio = source.WavDataUrl;
            }
        }
        else if (mode.NeedsVideo)
        {
            return $"{mode.Label} needs a video.";
        }
        string audio = $"{spec["audio"]}".Trim();
        if (audio.Length > 0)
        {
            (string wav, string error) = await RefStudio.PrepareAudio(session, audio, job.ID);
            if (error is not null)
            {
                return error;
            }
            job.RefAudio = wav;
        }
        else if (mode.NeedsAudio)
        {
            return $"{mode.Label} needs a voice clip.";
        }
        job.Ref = new JObject()
        {
            ["mode"] = mode.ID,
            ["pictures"] = job.RefImages.Count,
            ["has_video"] = job.RefVideo is not null,
            ["has_audio"] = job.RefAudio is not null,
            ["keep_sound"] = mode.ID == "swap" && job.SourceWav is not null && spec["keep_sound"]?.Value<bool>() != false,
            ["join"] = mode.ID == "extend" && spec["join"]?.Value<bool>() != false
        };
        if (job.Prompt.Length == 0 || spec["auto_prompt"]?.Value<bool>() == true)
        {
            JObject s = (JObject)spec.DeepClone();
            s["has_audio"] = job.RefAudio is not null;
            using CancellationTokenSource cancel = Utilities.TimedCancel(TimeSpan.FromMinutes(3));
            job.Prompt = await RefStudio.BuildPrompt(s, $"{job.Params["loras"]}", cancel.Token);
        }
        return null;
    }

    /// <summary>Restores this user's saved jobs once per server run (read-only), so history survives a SwarmUI restart.</summary>
    static void LoadSaved(Session session)
    {
        if (!LoadedUsers.TryAdd(session.User.UserID, true))
        {
            return;
        }
        string dir = JobsDir(session);
        if (!Directory.Exists(dir))
        {
            return;
        }
        foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
        {
            try
            {
                Job job = JsonConvert.DeserializeObject<Job>(File.ReadAllText(file));
                if (job is null || job.ID != Path.GetFileNameWithoutExtension(file))
                {
                    continue;
                }
                job.UserID = session.User.UserID;
                job.Session = session;
                if (job.State is "running" or "queued")
                {
                    job.State = "interrupted";
                    job.Error ??= "SwarmUI restarted while this job was running.";
                }
                Jobs.TryAdd(job.ID, job);
            }
            catch (Exception ex)
            {
                Logs.Debug($"[H3 Generate] Skipping unreadable job file {file}: {ex.Message}");
            }
        }
    }

    static JObject Describe(Job job, bool full)
    {
        JObject result = JObject.FromObject(job);
        result["Position"] = GpuQueue.Position(job.ID);
        if (GpuQueue.RunningEntry(job.ID) is GpuQueue.Entry live)
        {
            result["Live"] = new JObject() { ["percent"] = Math.Round(live.Percent, 3), ["part"] = live.Part, ["parts"] = live.Parts, ["step"] = Math.Round(live.Step, 3), ["phase"] = ComfyPhase.ToJson() };
        }
        if (!full)
        {
            result.Remove("Log");
        }
        return result;
    }

    [API.APIDescription("Your single generations, newest first (optionally only one kind), or one job in full when job_id is given.", "\"jobs\": [...]")]
    public static async Task<JObject> H3StudioGenerateStatus(Session session,
        [API.APIParameter("Optional job ID for one job with its log.")] string job_id = "",
        [API.APIParameter("Optional kind filter: image or video.")] string kind = "",
        [API.APIParameter("How many jobs to list.")] int limit = 60,
        [API.APIParameter("Optional engine filter: an engine ID, or !ID to leave that engine out.")] string engine = "")
    {
        LoadSaved(session);
        if (!string.IsNullOrWhiteSpace(job_id))
        {
            if (!Jobs.TryGetValue(job_id, out Job job) || job.UserID != session.User.UserID)
            {
                return new JObject() { ["error"] = "No such job." };
            }
            return new JObject() { ["job"] = Describe(job, true) };
        }
        IEnumerable<Job> mine = Jobs.Values.Where(j => j.UserID == session.User.UserID && (kind == "" || j.Kind == kind)
            && (engine == "" || (engine.StartsWith('!') ? j.Engine != engine[1..] : j.Engine == engine))).OrderByDescending(j => j.Created).Take(Math.Clamp(limit, 1, 500));
        return new JObject() { ["jobs"] = new JArray(mine.Select(j => Describe(j, false))) };
    }

    [API.APIDescription("Stops a single generation (after the current output; a queued one never starts).", "\"success\": true")]
    public static async Task<JObject> H3StudioGenerateCancel(Session session, [API.APIParameter("The job ID.")] string job_id)
    {
        if (!Jobs.TryGetValue(job_id, out Job job) || job.UserID != session.User.UserID)
        {
            return new JObject() { ["error"] = "No such job." };
        }
        job.Cancel.Cancel();
        return new JObject() { ["success"] = true };
    }

    [API.APIDescription("Removes a finished generation from the list (the image and video files stay in the output folder).", "\"success\": true")]
    public static async Task<JObject> H3StudioGenerateRemove(Session session, [API.APIParameter("The job ID.")] string job_id)
    {
        LoadSaved(session);
        if (!Jobs.TryGetValue(job_id, out Job job) || job.UserID != session.User.UserID)
        {
            return new JObject() { ["error"] = "No such job." };
        }
        if (job.State is "running" or "queued")
        {
            return new JObject() { ["error"] = "Stop the job before removing it." };
        }
        Jobs.TryRemove(job_id, out _);
        string file = Path.Combine(JobsDir(session), $"{job_id}.json");
        if (File.Exists(file))
        {
            File.Delete(file);
        }
        return new JObject() { ["success"] = true };
    }
}
