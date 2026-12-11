using System.Collections.Concurrent;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SwarmUI.Accounts;
using SwarmUI.Core;
using SwarmUI.Utils;
using SwarmUI.WebAPI;
using System.IO;

namespace H3Studio.Extensions;

/// <summary>Server-side storyboard: renders one clip per shot in order, optionally chaining each shot from the previous clip's last frame (FL2VA),
/// then joins all clips into one video. Runs on the server, so it keeps going when the browser is closed; progress is saved as JSON.</summary>
public static class StoryboardRunner
{
    /// <summary>One storyboard job. Serialized to Output/{user}/h3studio/jobs/{ID}.json after every change.</summary>
    public class Job
    {
        public string ID;
        public string Title;
        public string UserID;
        public string State = "queued";
        public List<string> Shots = [];
        /// <summary>Per-shot frame count (0 = use params.text2videoframes).</summary>
        public List<int> Frames = [];
        /// <summary>Per-shot chain flag: false starts that shot fresh (text-to-video) instead of from the previous clip's last frame.</summary>
        public List<bool> ChainFlags = [];
        public bool Chain = true;
        public int Current = -1;
        public List<string> Clips = [];
        public string Final;
        public string Error;
        public List<string> Log = [];
        public DateTimeOffset Created = DateTimeOffset.Now;
        public DateTimeOffset? Finished;

        [JsonIgnore] public JObject BaseParams;
        [JsonIgnore] public string InitImage;
        /// <summary>Optional keyframes (shots + 1 image data URLs): shot i runs FL2VA from keyframe i to keyframe i + 1.</summary>
        [JsonIgnore] public List<string> Keyframes = [];
        public bool UsesKeyframes;
        [JsonIgnore] public Session Session;
        [JsonIgnore] public CancellationTokenSource Cancel = new();
    }

    /// <summary>How many times one shot is retried after a failure (the ComfyUI watchdog restarts the backend after XPU errors).</summary>
    public const int ShotAttempts = 3;

    public static readonly ConcurrentDictionary<string, Job> Jobs = new();


    public static string JobsDir(Session session) => Path.Combine(Path.GetFullPath(Utilities.CombinePathWithAbsolute(Environment.CurrentDirectory, session.User.OutputDirectory)), "h3studio", "jobs");

    public static void Save(Job job)
    {
        lock (job)
        {
            Directory.CreateDirectory(JobsDir(job.Session));
            File.WriteAllText(Path.Combine(JobsDir(job.Session), $"{job.ID}.json"), JsonConvert.SerializeObject(job, Formatting.Indented));
        }
    }

    public static void AddLog(Job job, string message)
    {
        Logs.Info($"[H3 Storyboard {job.ID}] {message}");
        lock (job)
        {
            job.Log.Add($"{DateTimeOffset.Now:HH:mm:ss} {message}");
        }
        Save(job);
    }

    /// <summary>Extracts the last frame of an mp4 as a PNG data URL.</summary>
    public static async Task<string> LastFrameDataUrl(string clip)
    {
        string png = Path.Combine(Path.GetTempPath(), $"h3sb_{Guid.NewGuid():N}.png");
        try
        {
            int exitCode = -1;
            string log = await Utilities.QuickRunProcess(Utilities.FfmegLocation.Value, ["-y", "-hide_banner", "-loglevel", "error", "-sseof", "-0.5", "-i", clip, "-update", "1", "-frames:v", "1000", png], setExitCode: c => exitCode = c);
            if (exitCode != 0 || !File.Exists(png))
            {
                throw new InvalidOperationException($"ffmpeg could not extract the last frame of {Path.GetFileName(clip)}: {log}");
            }
            return $"data:image/png;base64,{Convert.ToBase64String(await File.ReadAllBytesAsync(png))}";
        }
        finally
        {
            File.Delete(png);
        }
    }

    /// <summary>Builds the generation input for one shot. Shot 0 is text-to-video (or FL2VA from the given init image); chained shots start from the previous clip's last frame.</summary>
    public static JObject ShotInput(Job job, int index, string initImage, string endImage = null)
    {
        JObject raw = (JObject)job.BaseParams.DeepClone();
        raw["prompt"] = job.Shots[index];
        if (index < job.Frames.Count && job.Frames[index] > 0)
        {
            raw["text2videoframes"] = job.Frames[index];
        }
        if (raw.TryGetValue("seed", out JToken seed) && seed.Value<long>() >= 0)
        {
            raw["seed"] = seed.Value<long>() + index;
        }
        if (initImage is not null)
        {
            raw["initimage"] = initImage;
            raw["initimagecreativity"] = 0;
            raw["videomodel"] = raw["model"];
            raw["videoframes"] = raw["text2videoframes"];
            raw["videosteps"] = raw["steps"];
            raw["videocfg"] = raw["cfgscale"];
            raw["videoresolution"] = "Image";
            raw.Remove("text2videoframes");
            if (endImage is not null)
            {
                raw["videoendimage"] = endImage;
            }
        }
        return raw;
    }

    public static async Task Run(Job job)
    {
        IDisposable gpu = null;
        try
        {
            gpu = await GpuQueue.Enter(job.ID, "storyboard", job.Title, job.UserID, job.Cancel.Token);
            job.State = "running";
            AddLog(job, $"Started: {job.Shots.Count} shots, chain={job.Chain}.");
            string userRoot = Path.GetFullPath(Utilities.CombinePathWithAbsolute(Environment.CurrentDirectory, job.Session.User.OutputDirectory));
            string previousClip = null;
            for (int i = 0; i < job.Shots.Count; i++)
            {
                job.Cancel.Token.ThrowIfCancellationRequested();
                job.Current = i;
                bool chainThis = job.Chain && (i >= job.ChainFlags.Count || job.ChainFlags[i]);
                string init = i == 0 ? job.InitImage : (chainThis && previousClip is not null ? await LastFrameDataUrl(previousClip) : null);
                string end = null;
                if (job.UsesKeyframes)
                {
                    init = job.Keyframes[i];
                    end = job.Keyframes[i + 1];
                }
                string clipUrl = null;
                for (int attempt = 1; attempt <= ShotAttempts && clipUrl is null; attempt++)
                {
                    job.Cancel.Token.ThrowIfCancellationRequested();
                    DateTimeOffset start = DateTimeOffset.Now;
                    JObject result = await GpuQueue.Generate(job.ID, job.Session, ShotInput(job, i, init, end), i, job.Shots.Count);
                    string url = (result["images"] as JArray)?.Select(t => $"{t}").FirstOrDefault(u => u.EndsWith(".mp4"));
                    if (url is not null)
                    {
                        clipUrl = url;
                        AddLog(job, $"Shot {i + 1}/{job.Shots.Count} done in {(DateTimeOffset.Now - start).TotalSeconds:0}s{(init is null ? "" : " (from previous frame)")}.");
                        break;
                    }
                    AddLog(job, $"Shot {i + 1} attempt {attempt} failed: {result["error"] ?? result}");
                    await Task.Delay(TimeSpan.FromSeconds(20), job.Cancel.Token); // let the watchdog-restarted ComfyUI come back
                }
                if (clipUrl is null)
                {
                    throw new InvalidOperationException($"Shot {i + 1} failed {ShotAttempts} times.");
                }
                lock (job)
                {
                    job.Clips.Add(clipUrl);
                }
                // Swarm can answer before the output file is fully written: wait for it.
                previousClip = null;
                for (int wait = 0; wait < 120 && previousClip is null; wait++)
                {
                    previousClip = H3StudioExtension.ResolveOwnOutput(job.Session, clipUrl, userRoot);
                    if (previousClip is null)
                    {
                        await Task.Delay(500, job.Cancel.Token);
                    }
                }
                if (previousClip is null)
                {
                    throw new InvalidOperationException($"Clip not found on disk: {clipUrl}");
                }
                await Task.Delay(1000, job.Cancel.Token);
                Save(job);
            }
            List<string> files = [.. job.Clips.Select(c => H3StudioExtension.ResolveOwnOutput(job.Session, c, userRoot))];
            if (files.Count == 1)
            {
                job.Final = job.Clips[0];
            }
            else
            {
                (string video, string error) = await H3StudioExtension.ConcatClipFiles(job.Session, files, $"storyboard_{job.ID}");
                if (error is not null)
                {
                    throw new InvalidOperationException(error);
                }
                job.Final = video;
            }
            job.State = "done";
            AddLog(job, $"Finished: {job.Final}");
        }
        catch (OperationCanceledException)
        {
            job.State = "cancelled";
            AddLog(job, "Cancelled.");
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
            Save(job);
            gpu?.Dispose();
        }
    }

    [API.APIDescription("Starts a server-side storyboard job: one clip per shot, chained by last frame, then joined. Keeps running if the browser closes.", "\"job_id\": \"...\"")]
    public static async Task<JObject> H3StudioStoryboardStart(Session session,
        [API.APIParameter("Body: shots (array of prompt strings, or objects {prompt, seconds, chain}), or storyboard (a planner storyboard: character, style, audio, shots[{seconds, chain, action, camera, prompt?}]); params (generation parameters shared by all shots, eg model, loras, steps, cfgscale, width, height, text2videoframes, videofps, seed), chain (bool, default true), init_image (optional data URL for shot 1), keyframes (optional: shots+1 images, as data URLs or your own image View URLs, scaled to params width x height; shot i goes from keyframe i to keyframe i+1 with FL2VA), title (optional).")] JObject raw)
    {
        List<string> shots = [];
        List<int> frames = [];
        List<bool> chainFlags = [];
        int fps = raw["params"]?["videofps"]?.Value<int>() ?? 24;
        JArray shotItems = raw["storyboard"] is JObject board ? board["shots"] as JArray ?? [] : raw["shots"] as JArray ?? [];
        foreach (JToken item in shotItems)
        {
            string prompt = item is JObject o ? (raw["storyboard"] is JObject sb ? StoryboardPlanner.ComposePrompt(sb, o) : $"{o["prompt"]}") : $"{item}";
            if (string.IsNullOrWhiteSpace(prompt))
            {
                continue;
            }
            shots.Add(prompt.Trim());
            double seconds = item is JObject so ? so["seconds"]?.Value<double>() ?? 0 : 0;
            frames.Add(seconds > 0 ? StoryboardPlanner.FramesFor(seconds, fps) : 0);
            chainFlags.Add(item is JObject co ? co["chain"]?.Value<bool>() ?? true : true);
        }
        if (raw["storyboard"] is JObject titled && raw["title"] is null)
        {
            raw["title"] = titled["title"];
        }
        if (shots.Count == 0)
        {
            return new JObject() { ["error"] = "No shots given." };
        }
        if (raw["params"] is not JObject baseParams || !baseParams.ContainsKey("model"))
        {
            return new JObject() { ["error"] = "params.model is required." };
        }
        baseParams = (JObject)baseParams.DeepClone();
        foreach (string key in new[] { "session_id", "prompt", "images", "initimage", "videoendimage", "presets" }) // presets would be applied server-side over every value below
        {
            baseParams.Remove(key);
        }
        Job job = new()
        {
            ID = $"{DateTimeOffset.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}",
            Title = $"{raw["title"] ?? ""}",
            UserID = session.User.UserID,
            Shots = shots,
            Frames = frames,
            ChainFlags = chainFlags,
            Chain = raw["chain"]?.Value<bool>() ?? true,
            BaseParams = baseParams,
            InitImage = raw["init_image"]?.ToString() is string img && img.StartsWith("data:image/") ? img : null,
            Session = session
        };
        List<string> keyframes = [.. (raw["keyframes"] as JArray ?? []).Select(k => $"{k}")];
        if (keyframes.Count > 0)
        {
            if (keyframes.Count != shots.Count + 1)
            {
                return new JObject() { ["error"] = $"keyframes must be {shots.Count + 1} images (one more than shots), got {keyframes.Count}." };
            }
            // Video size follows the init image ("videoresolution": "Image"), so every keyframe is scaled to the requested width x height first.
            int width = baseParams["width"]?.Value<int>() ?? 0, height = baseParams["height"]?.Value<int>() ?? 0;
            List<string> prepared = [];
            for (int i = 0; i < keyframes.Count; i++)
            {
                string frame = await KeyframeGenerator.PrepareImage(session, keyframes[i], width, height);
                if (frame is null)
                {
                    return new JObject() { ["error"] = $"Keyframe {i} is not an image data URL or one of your own images." };
                }
                prepared.Add(frame);
            }
            job.Keyframes = prepared;
            job.UsesKeyframes = true;
        }
        Jobs[job.ID] = job;
        Save(job);
        _ = Utilities.RunCheckedTask(() => Run(job));
        return new JObject() { ["job_id"] = job.ID, ["shots"] = shots.Count };
    }

    /// <summary>Restores jobs saved by earlier server runs (read-only), so the list survives a SwarmUI restart. Unfinished ones are marked interrupted.</summary>
    public static void LoadSavedJobs(Session session)
    {
        string dir = JobsDir(session);
        if (!Directory.Exists(dir))
        {
            return;
        }
        foreach (string file in Directory.EnumerateFiles(dir, "*.json"))
        {
            string id = Path.GetFileNameWithoutExtension(file);
            if (Jobs.ContainsKey(id))
            {
                continue;
            }
            try
            {
                Job job = JsonConvert.DeserializeObject<Job>(File.ReadAllText(file));
                if (job is null || job.ID != id)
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
                Jobs.TryAdd(id, job);
            }
            catch (Exception ex)
            {
                Logs.Debug($"[H3 Storyboard] Skipping unreadable job file {file}: {ex.Message}");
            }
        }
    }

    [API.APIDescription("Lists your storyboard jobs (newest first), or one job in full when job_id is given.", "\"jobs\": [...]")]
    public static async Task<JObject> H3StudioStoryboardStatus(Session session,
        [API.APIParameter("Optional job ID for full detail including the log.")] string job_id = "")
    {
        LoadSavedJobs(session);
        IEnumerable<Job> mine = Jobs.Values.Where(j => j.UserID == session.User.UserID).OrderByDescending(j => j.Created);
        if (!string.IsNullOrWhiteSpace(job_id))
        {
            Job job = mine.FirstOrDefault(j => j.ID == job_id);
            if (job is null)
            {
                return new JObject() { ["error"] = "No such job." };
            }
            JObject detail = JObject.FromObject(job);
            detail["Position"] = GpuQueue.Position(job.ID);
            return new JObject() { ["job"] = detail };
        }
        return new JObject() { ["jobs"] = new JArray(mine.Take(20).Select(j => new JObject()
        {
            ["id"] = j.ID, ["title"] = j.Title, ["state"] = j.State, ["current"] = j.Current, ["total"] = j.Shots.Count,
            ["done"] = j.Clips.Count, ["final"] = j.Final, ["error"] = j.Error, ["last_log"] = j.Log.LastOrDefault(), ["position"] = GpuQueue.Position(j.ID)
        })) };
    }

    [API.APIDescription("Cancels a storyboard job after its current shot.", "\"success\": true")]
    public static async Task<JObject> H3StudioStoryboardCancel(Session session,
        [API.APIParameter("The job ID.")] string job_id)
    {
        if (!Jobs.TryGetValue(job_id, out Job job) || job.UserID != session.User.UserID)
        {
            return new JObject() { ["error"] = "No such job." };
        }
        job.Cancel.Cancel();
        return new JObject() { ["success"] = true };
    }
}
