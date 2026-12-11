using System.Collections.Concurrent;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SwarmUI.Accounts;
using SwarmUI.Core;
using SwarmUI.Utils;
using SwarmUI.WebAPI;
using System.IO;

namespace H3Studio.Extensions;

/// <summary>Keyframe mode: draws the N+1 still frames of a storyboard with H3-Image (each conditioned on one character reference image),
/// so the video runner can fill each shot between two fixed frames (FL2VA) and the character stays the same for minutes.</summary>
public static class KeyframeGenerator
{
    public class Job
    {
        public string ID;
        public string UserID;
        public string State = "queued";
        public string Reference;
        /// <summary>One entry per keyframe (shots + 1): View URL, or null when not drawn.</summary>
        public List<string> Frames = [];
        public List<int> Todo = [];
        public int Current = -1;
        public string Error;
        public List<string> Log = [];
        public DateTimeOffset Created = DateTimeOffset.Now;
        [JsonIgnore] public JObject Storyboard;
        [JsonIgnore] public JObject Params;
        [JsonIgnore] public bool MakeReference;
        [JsonIgnore] public Session Session;
        [JsonIgnore] public CancellationTokenSource Cancel = new();
    }

    public static readonly ConcurrentDictionary<string, Job> Jobs = new();

    /// <summary>H3-Image settings used when the request leaves them out (tested on a 12 GB B580: about 38 s per 1280x704 frame).</summary>
    public static JObject DefaultParams() => new()
    {
        ["model"] = "minimax_h3_image_pruned-Q4_K_M.gguf",
        ["steps"] = 6,
        ["cfgscale"] = 1,
        ["sampler"] = "euler",
        ["scheduler"] = "simple",
        ["width"] = 1280,
        ["height"] = 704
    };

    public const string SamePerson = "The same person from the reference image, with exactly the same face, hair, outfit and accessories.";

    static string Sentence(string text)
    {
        text = (text ?? "").Trim();
        return text.Length == 0 || ".!?".Contains(text[^1]) ? text : text + ".";
    }

    /// <summary>The description of keyframe i: the storyboard's start_frame for 0, else the end_frame of shot i-1 (falling back to its action or prompt).</summary>
    public static string FrameDescription(JObject storyboard, int index)
    {
        JArray shots = storyboard["shots"] as JArray ?? [];
        if (index == 0)
        {
            string start = $"{storyboard["start_frame"]}".Trim();
            return start.Length > 0 ? start : shots.Count > 0 ? FirstSentence($"{shots[0]["action"]} {shots[0]["prompt"]}") : "";
        }
        JToken shot = shots[index - 1];
        string end = $"{shot["end_frame"]}".Trim();
        return end.Length > 0 ? end : FirstSentence($"{shot["action"]} {shot["prompt"]}".Trim());
    }

    static string FirstSentence(string text)
    {
        text = text.Trim();
        int dot = text.IndexOf(". ");
        return dot > 0 ? text[..(dot + 1)] : text;
    }

    public static string FramePrompt(JObject storyboard, int index, bool hasReference)
    {
        string character = Sentence(StoryboardPlanner.CleanEnglish($"{storyboard["character"]}"));
        string description = Sentence(StoryboardPlanner.CleanEnglish(FrameDescription(storyboard, index)));
        string style = Sentence(StoryboardPlanner.CleanEnglish($"{storyboard["style"]}"));
        return string.Join(" ", new[] { hasReference ? SamePerson : "", description, character.Length > 0 ? $"Character: {character}" : "", style, "Realistic photograph, sharp focus." }.Where(p => p.Length > 0));
    }

    static string UserRoot(Session session) => Path.GetFullPath(Utilities.CombinePathWithAbsolute(Environment.CurrentDirectory, session.User.OutputDirectory));

    /// <summary>Resolves a 'View/{user}/...' image URL to a file inside the user's own output folder, or null.</summary>
    public static string ResolveOwnImage(Session session, string viewUrl)
    {
        string prefix = $"View/{session.User.UserID}/";
        if (viewUrl is null || !viewUrl.StartsWith(prefix))
        {
            return null;
        }
        string root = UserRoot(session);
        string full = Path.GetFullPath(Path.Combine(root, Uri.UnescapeDataString(viewUrl[prefix.Length..].Split('?')[0])));
        string ext = Path.GetExtension(full).ToLowerInvariant();
        if (!full.StartsWith(root + Path.DirectorySeparatorChar) || ext is not (".png" or ".jpg" or ".jpeg" or ".webp") || !File.Exists(full))
        {
            return null;
        }
        return full;
    }

    /// <summary>Turns a data URL or one of the user's own image View URLs into a PNG data URL, scaled to width x height (or to the given width keeping aspect when height is 0).
    /// Returns null if the source is not usable.</summary>
    public static async Task<string> PrepareImage(Session session, string source, int width, int height)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return null;
        }
        string temp = Path.Combine(Path.GetTempPath(), $"h3kf_{Guid.NewGuid():N}");
        string input = null;
        try
        {
            if (source.StartsWith("data:image/"))
            {
                int comma = source.IndexOf(',');
                if (comma < 0)
                {
                    return null;
                }
                input = temp + ".in";
                await File.WriteAllBytesAsync(input, Convert.FromBase64String(source[(comma + 1)..]));
            }
            else
            {
                input = ResolveOwnImage(session, source);
                if (input is null)
                {
                    return null;
                }
            }
            if (width <= 0)
            {
                return $"data:image/png;base64,{Convert.ToBase64String(await File.ReadAllBytesAsync(input))}";
            }
            string output = temp + ".png";
            int exitCode = -1;
            string scale = height > 0 ? $"scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height}" : $"scale={width}:-2";
            string log = await Utilities.QuickRunProcess(Utilities.FfmegLocation.Value, ["-y", "-hide_banner", "-loglevel", "error", "-i", input, "-vf", scale, "-frames:v", "1", output], setExitCode: c => exitCode = c);
            if (exitCode != 0 || !File.Exists(output))
            {
                throw new InvalidOperationException($"ffmpeg could not scale the image: {log}");
            }
            return $"data:image/png;base64,{Convert.ToBase64String(await File.ReadAllBytesAsync(output))}";
        }
        finally
        {
            foreach (string f in new[] { temp + ".in", temp + ".png" })
            {
                if (File.Exists(f))
                {
                    File.Delete(f);
                }
            }
        }
    }

    static void AddLog(Job job, string message)
    {
        Logs.Info($"[H3 Keyframes {job.ID}] {message}");
        lock (job)
        {
            job.Log.Add($"{DateTimeOffset.Now:HH:mm:ss} {message}");
        }
    }

    /// <summary>Generates one image, retrying after backend failures, and waits until the file exists.</summary>
    static async Task<string> GenerateImage(Job job, JObject input, string what)
    {
        for (int attempt = 1; attempt <= StoryboardRunner.ShotAttempts; attempt++)
        {
            job.Cancel.Token.ThrowIfCancellationRequested();
            DateTimeOffset start = DateTimeOffset.Now;
            int done = job.Todo.Count(i => i < job.Frames.Count && job.Frames[i] is not null);
            JObject result = await GpuQueue.Generate(job.ID, job.Session, (JObject)input.DeepClone(), done, Math.Max(1, job.Todo.Count));
            string url = (result["images"] as JArray)?.Select(t => $"{t}").FirstOrDefault(u => !u.EndsWith(".mp4"));
            if (url is not null)
            {
                for (int wait = 0; wait < 120 && ResolveOwnImage(job.Session, url) is null; wait++)
                {
                    await Task.Delay(500, job.Cancel.Token);
                }
                AddLog(job, $"{what} done in {(DateTimeOffset.Now - start).TotalSeconds:0}s.");
                return url;
            }
            AddLog(job, $"{what} attempt {attempt} failed: {result["error"] ?? result}");
            await Task.Delay(TimeSpan.FromSeconds(20), job.Cancel.Token);
        }
        throw new InvalidOperationException($"{what} failed {StoryboardRunner.ShotAttempts} times.");
    }

    public static async Task Run(Job job)
    {
        IDisposable gpu = null;
        try
        {
            gpu = await GpuQueue.Enter(job.ID, "keyframes", "關鍵影格", job.UserID, job.Cancel.Token);
            job.State = "running";
            long seed = job.Params["seed"]?.Value<long>() ?? -1;
            if (job.Reference is null && job.MakeReference)
            {
                JObject input = (JObject)job.Params.DeepClone();
                input["prompt"] = $"Full-body photo of {StoryboardPlanner.CleanEnglish($"{job.Storyboard["character"]}")}, standing and facing the camera on a quiet street, natural daylight. Realistic photograph, sharp focus.";
                if (seed >= 0)
                {
                    input["seed"] = seed + 999;
                }
                job.Current = -1;
                job.Reference = await GenerateImage(job, input, "Reference image");
            }
            // One reference only: a second image runs the H3-Image text encoder out of memory on 12 GB. A 640-wide copy is enough to carry the identity.
            string reference = job.Reference is null ? null : await PrepareImage(job.Session, job.Reference, 640, 0);
            if (job.Reference is not null && reference is null)
            {
                throw new InvalidOperationException("The reference image could not be read.");
            }
            AddLog(job, $"Drawing {job.Todo.Count} keyframe(s){(reference is null ? " without a reference image" : " from the reference image")}.");
            foreach (int index in job.Todo)
            {
                job.Cancel.Token.ThrowIfCancellationRequested();
                job.Current = index;
                JObject input = (JObject)job.Params.DeepClone();
                input["prompt"] = FramePrompt(job.Storyboard, index, reference is not null);
                if (reference is not null)
                {
                    input["promptimages"] = reference;
                }
                if (seed >= 0)
                {
                    input["seed"] = seed + index;
                }
                string url = await GenerateImage(job, input, $"Keyframe {index}");
                lock (job)
                {
                    job.Frames[index] = url;
                }
            }
            job.State = "done";
            AddLog(job, "Finished.");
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
            gpu?.Dispose();
        }
    }

    [API.APIDescription("Starts drawing storyboard keyframes with H3-Image (shots + 1 frames). Poll H3StudioKeyframesStatus.", "\"job_id\": \"...\"")]
    public static async Task<JObject> H3StudioKeyframesStart(Session session,
        [API.APIParameter("Body: storyboard (character, style, start_frame, shots[{end_frame, action}], keyframes (optional existing URLs, kept)), reference (optional data URL or your own image View URL), make_reference (bool: draw a reference from the character text first when none is given), indices (optional keyframe indices to draw; default: all missing), params (optional H3-Image settings: model, steps, cfgscale, sampler, scheduler, width, height, seed).")] JObject raw)
    {
        if (raw["storyboard"] is not JObject storyboard || storyboard["shots"] is not JArray shots || shots.Count == 0)
        {
            return new JObject() { ["error"] = "storyboard.shots is required." };
        }
        int count = shots.Count + 1;
        List<string> existing = [.. Enumerable.Range(0, count).Select(i => storyboard["keyframes"] is JArray k && i < k.Count && k[i].Type == JTokenType.String ? $"{k[i]}" : null)];
        List<int> todo = raw["indices"] is JArray wanted && wanted.Count > 0
            ? [.. wanted.Select(t => t.Value<int>()).Where(i => i >= 0 && i < count).Distinct().Order()]
            : [.. Enumerable.Range(0, count).Where(i => string.IsNullOrWhiteSpace(existing[i]))];
        bool makeReference = raw["make_reference"]?.Value<bool>() ?? false;
        string reference = $"{raw["reference"] ?? storyboard["reference"]}".Trim();
        if (todo.Count == 0 && !(makeReference && reference.Length == 0))
        {
            return new JObject() { ["error"] = "Nothing to draw: every keyframe already exists (pass indices to redraw some)." };
        }
        List<int> undescribed = [.. todo.Where(i => FrameDescription(storyboard, i).Length == 0)];
        if (undescribed.Count > 0)
        {
            return new JObject() { ["error"] = $"Keyframe(s) {string.Join(", ", undescribed)} have no description: fill the opening frame and each shot's end frame." };
        }
        JObject imageParams = DefaultParams();
        if (raw["params"] is JObject given)
        {
            foreach (JProperty prop in given.Properties().Where(p => p.Value.Type != JTokenType.Null && $"{p.Value}" != ""))
            {
                imageParams[prop.Name] = prop.Value;
            }
        }
        foreach (string key in new[] { "session_id", "prompt", "images", "initimage", "videoendimage", "promptimages", "loras", "loraweights", "text2videoframes", "videomodel" })
        {
            imageParams.Remove(key);
        }
        Job job = new()
        {
            ID = $"{DateTimeOffset.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}",
            UserID = session.User.UserID,
            Reference = reference.Length > 0 ? reference : null,
            Frames = existing,
            Todo = todo,
            Storyboard = (JObject)storyboard.DeepClone(),
            Params = imageParams,
            MakeReference = makeReference,
            Session = session
        };
        if (job.Reference is not null && !job.Reference.StartsWith("data:image/") && ResolveOwnImage(session, job.Reference) is null)
        {
            return new JObject() { ["error"] = "The reference must be an image data URL or one of your own generated images." };
        }
        Jobs[job.ID] = job;
        _ = Utilities.RunCheckedTask(() => Run(job));
        return new JObject() { ["job_id"] = job.ID, ["todo"] = new JArray(todo) };
    }

    [API.APIDescription("Progress of a keyframe job: frames (View URLs, null where not drawn yet), reference, state, log.", "\"job\": {...}")]
    public static async Task<JObject> H3StudioKeyframesStatus(Session session, [API.APIParameter("The keyframe job ID.")] string job_id)
    {
        if (!Jobs.TryGetValue(job_id, out Job job) || job.UserID != session.User.UserID)
        {
            return new JObject() { ["error"] = "No such keyframe job." };
        }
        JObject result = JObject.FromObject(job);
        result["Position"] = GpuQueue.Position(job.ID);
        if (job.Reference is not null && job.Reference.StartsWith("data:"))
        {
            result["Reference"] = "(uploaded image)";
        }
        return new JObject() { ["job"] = result };
    }

    [API.APIDescription("Cancels a keyframe job after its current image.", "\"success\": true")]
    public static async Task<JObject> H3StudioKeyframesCancel(Session session, [API.APIParameter("The keyframe job ID.")] string job_id)
    {
        if (!Jobs.TryGetValue(job_id, out Job job) || job.UserID != session.User.UserID)
        {
            return new JObject() { ["error"] = "No such keyframe job." };
        }
        job.Cancel.Cancel();
        return new JObject() { ["success"] = true };
    }
}
