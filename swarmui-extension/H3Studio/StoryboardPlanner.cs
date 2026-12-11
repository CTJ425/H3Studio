using System.Collections.Concurrent;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SwarmUI.Accounts;
using SwarmUI.Core;
using SwarmUI.Utils;
using SwarmUI.WebAPI;
using System.IO;

namespace H3Studio.Extensions;

/// <summary>Writes storyboards with a local LLM (llama.cpp server, OpenAI-compatible, JSON-schema constrained output).
/// A storyboard is JSON: title, character, style, audio, segments[], shots[{seconds, chain, scene_zh, action, camera, prompt?}].
/// The same format is used for LLM output, import/export and saved files; StoryboardRunner turns it into clips.</summary>
public static class StoryboardPlanner
{
    /// <summary>LLM connection settings, editable in Data/H3Studio/llm.json.</summary>
    public class LlmSettings
    {
        public string url = "http://127.0.0.1:8090";
        public string api_key = "";
        public string default_model = "Qwen3.6-35B-A3B-uncensored-heretic-Q4_K_M";
    }

    public static string LlmSettingsFile => Path.GetFullPath(Utilities.CombinePathWithAbsolute(Environment.CurrentDirectory, Program.ServerSettings.Paths.DataPath, "H3Studio/llm.json"));

    public static LlmSettings LoadSettings()
    {
        string file = LlmSettingsFile;
        if (!File.Exists(file))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, JsonConvert.SerializeObject(new LlmSettings(), Formatting.Indented));
        }
        return JsonConvert.DeserializeObject<LlmSettings>(File.ReadAllText(file)) ?? new();
    }

    /// <summary>Dedicated client: CPU generation of a long storyboard batch can take minutes.</summary>
    public static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };

    /// <summary>The CPU LLM serves one request at a time.</summary>
    public static readonly SemaphoreSlim LlmLock = new(1, 1);

    public const string SystemPrompt = """
        You are a film director writing storyboards for MiniMax-H3, an AI video model that renders one 4-10 second clip per shot.
        Rules:
        - Every clip is generated independently from its text, so each shot must be self-contained and visual: describe what is visible and moving, never thoughts or backstory.
        - One clear action per shot, with a concrete location, light, and camera movement. No cuts inside a shot.
        - Vary locations, actions, framing (wide, medium, close-up) and camera moves across the storyboard; never repeat the same beat.
        - Show only the main character. Add another person only when the story needs them, and then describe that person fully (gender, age, hair, clothing, for example "a bald middle-aged man in a navy apron") every time they are mentioned, in the action and in the end_frame; never write "the man", "a vendor", "staff", crowds or passers-by. A person in a shot's end_frame must already be in its starting still or walk into frame during the action.
        - Props: when a prop first appears, say which hand holds it or where it is carried (shoulder, bag); it stays there until an action on screen moves it. Bags and carried items never vanish or switch sides between shots.
        - No insert shots: never frame only hands, objects, food or screens. Close-ups are of her face; every end_frame shows her recognizably (face visible, medium shot or wider), because the keyframe is drawn from it.
        - camera: shot size (wide / medium-wide / medium / close-up), angle (eye-level, low angle, high angle, side view, back three-quarter view) and one movement (static, slow tracking beside or in front, dolly in, pull back, pan, handheld); add a foreground element when it helps depth.
        - end_frame: the still image at the very end of the shot (her pose, place, light, framing), written so an image model can draw it; the next shot's action starts from it.
        - Continuity: every shot starts from the previous shot's end_frame and is one unbroken take. Between its starting still and its end_frame change at most one of place or posture (standing/walking, sitting, lying, kneeling): to reach a new place she walks there on screen in the same posture; to sit down or stand up she does it where she is. Never end in a different place and a different posture at once.
        - Fields character, style, audio, scene_en, action, camera and end_frame are English only. Fields scene_zh, action_zh, camera_zh and end_frame_zh are Traditional Chinese only: action_zh, camera_zh and end_frame_zh say exactly what action, camera and end_frame say, so a reader can check one against the other.
        - Output only the JSON requested.
        """;

    /// <summary>System prompt for H3StudioTranslate: a plain translator, so it neither invents shots nor keeps English "because camera fields are English".</summary>
    public const string TranslatorPrompt = """
        You are a precise translator between English and Traditional Chinese for AI video prompts.
        Translate exactly what each field says, nothing more: no new sentences, no extra details, no field names, no notes.
        Output only the JSON requested.
        """;

    public static readonly JObject OutlineSchema = JObject.Parse("""
        {"type":"object","properties":{
          "title":{"type":"string"},
          "character":{"type":"string"},
          "style":{"type":"string"},
          "audio":{"type":"string"},
          "start_frame":{"type":"string"},
          "segments":{"type":"array","minItems":1,"items":{"type":"object","properties":{
            "scene_zh":{"type":"string"},"scene_en":{"type":"string"},"seconds":{"type":"integer"},"cut":{"type":"boolean"}},
            "required":["scene_zh","scene_en","seconds","cut"]}}},
         "required":["title","character","style","audio","start_frame","segments"]}
        """);

    public static JObject ShotsSchema(int count, int minSeconds, int maxSeconds)
    {
        JObject item = JObject.Parse("""
            {"type":"object","properties":{"seconds":{"type":"integer"},"scene_zh":{"type":"string"},"action":{"type":"string"},"action_zh":{"type":"string"},
             "camera":{"type":"string"},"camera_zh":{"type":"string"},"end_frame":{"type":"string"},"end_frame_zh":{"type":"string"}},
             "required":["seconds","scene_zh","action","action_zh","camera","camera_zh","end_frame","end_frame_zh"]}
            """);
        item["properties"]["seconds"]["minimum"] = minSeconds;
        item["properties"]["seconds"]["maximum"] = maxSeconds;
        JObject shots = new() { ["type"] = "array", ["minItems"] = count, ["maxItems"] = count, ["items"] = item };
        return new JObject() { ["type"] = "object", ["properties"] = new JObject() { ["shots"] = shots }, ["required"] = new JArray("shots") };
    }

    /// <summary>Calls the LLM with a JSON schema and returns the parsed object.</summary>
    /// <param name="temperature">0.8 for writing; checks use 0 so the same storyboard always gets the same verdict.</param>
    public static Task<(JObject result, int tokens, double tokensPerSecond)> Chat(string model, string user, JObject schema, int maxTokens, CancellationToken cancel, double temperature = 0.8, string system = null)
        => ChatCore(model, user, schema, maxTokens, cancel, temperature, system);

    /// <summary>Like <see cref="Chat"/>, with a multimodal user message (text and image_url parts) for the vision model.</summary>
    public static Task<(JObject result, int tokens, double tokensPerSecond)> ChatContent(JArray content, JObject schema, int maxTokens, CancellationToken cancel, double temperature = 0.3)
        => ChatCore(null, content, schema, maxTokens, cancel, temperature, "You describe pictures and video frames precisely and factually for AI video prompts. Output only the JSON requested.");

    static async Task<(JObject result, int tokens, double tokensPerSecond)> ChatCore(string model, JToken user, JObject schema, int maxTokens, CancellationToken cancel, double temperature, string system)
    {
        LlmSettings settings = LoadSettings();
        JObject body = new()
        {
            ["model"] = string.IsNullOrWhiteSpace(model) ? settings.default_model : model,
            ["messages"] = new JArray(new JObject() { ["role"] = "system", ["content"] = system ?? SystemPrompt }, new JObject() { ["role"] = "user", ["content"] = user }),
            ["temperature"] = temperature,
            ["max_tokens"] = maxTokens,
            ["response_format"] = new JObject() { ["type"] = "json_schema", ["json_schema"] = new JObject() { ["name"] = "out", ["schema"] = schema } }
        };
        using HttpRequestMessage request = new(HttpMethod.Post, $"{settings.url.TrimEnd('/')}/v1/chat/completions") { Content = new StringContent(body.ToString(), Encoding.UTF8, "application/json") };
        if (!string.IsNullOrWhiteSpace(settings.api_key))
        {
            request.Headers.Authorization = new("Bearer", settings.api_key);
        }
        await LlmLock.WaitAsync(cancel);
        try
        {
            using HttpResponseMessage response = await Http.SendAsync(request, cancel);
            string text = await response.Content.ReadAsStringAsync(cancel);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"LLM server returned {(int)response.StatusCode}: {text[..Math.Min(text.Length, 300)]}");
            }
            JObject reply = JObject.Parse(text);
            string content = $"{reply["choices"]?[0]?["message"]?["content"]}";
            return (JObject.Parse(content), reply["timings"]?["predicted_n"]?.Value<int>() ?? 0, reply["timings"]?["predicted_per_second"]?.Value<double>() ?? 0);
        }
        finally
        {
            LlmLock.Release();
        }
    }

    /// <summary>Removes stray whitespace and parenthesized CJK glosses that models add to English fields.</summary>
    public static string CleanEnglish(string text) => Regex.Replace(Regex.Replace(text ?? "", @"\s*[（(][^()（）]*\p{IsCJKUnifiedIdeographs}[^()（）]*[)）]", ""), @"\s+", " ").Trim();

    public static string CleanText(string text) => Regex.Replace(text ?? "", @"\s+", " ").Trim();

    /// <summary>Frame count for a clip length, snapped to 8n+1 as MiniMax-H3 expects.</summary>
    public static int FramesFor(double seconds, int fps) => Math.Max(1, (int)Math.Round(seconds * fps / 8)) * 8 + 1;

    static string Sentence(string text)
    {
        text = (text ?? "").Trim();
        return text.Length == 0 || ".!?".Contains(text[^1]) ? text : text + ".";
    }

    /// <summary>The final video prompt for one shot: the fixed character text plus this shot's action and camera, then style and audio. A shot with its own 'prompt' (imported plain text) is used as-is.</summary>
    public static string ComposePrompt(JObject storyboard, JObject shot)
    {
        string own = $"{shot["prompt"]}".Trim();
        string action = CleanEnglish($"{shot["action"]}");
        if (own.Length > 0 && action.Length == 0)
        {
            return own;
        }
        List<string> parts = [Sentence($"{storyboard["character"]}"), Sentence(action)];
        string camera = CleanEnglish($"{shot["camera"]}");
        if (camera.Length > 0)
        {
            parts.Add(Sentence($"Camera: {camera}"));
        }
        parts.Add(Sentence($"{storyboard["style"]}"));
        string audio = $"{storyboard["audio"]}".Trim();
        if (audio.Length > 0)
        {
            parts.Add(Sentence($"Audio: {audio}"));
        }
        return string.Join(" ", parts.Where(p => p.Length > 0));
    }

    /// <summary>One planning job (writing a storyboard takes minutes on CPU).</summary>
    public class Plan
    {
        public string ID;
        public string UserID;
        public string State = "running";
        public string Topic;
        /// <summary>Optional user-written fields: used as given (English) or translated and completed (other languages).</summary>
        public string Character = "", Style = "", Audio = "";
        /// <summary>Optional user outline: one segment per line, in order, each with its own seconds (0 = share the rest).</summary>
        public List<(int Seconds, string Text)> Outline = [];
        public int TotalSeconds;
        public string Model;
        public int Step;
        public int Steps;
        public string Error;
        public List<string> Log = [];
        public JObject Storyboard;
        public string SavedAs;
        public DateTimeOffset Created = DateTimeOffset.Now;
        [JsonIgnore] public Session Session;
        [JsonIgnore] public CancellationTokenSource Cancel = new();
    }

    public static readonly ConcurrentDictionary<string, Plan> Plans = new();

    public static string StoryboardsDir(Session session) => Path.Combine(Path.GetFullPath(Utilities.CombinePathWithAbsolute(Environment.CurrentDirectory, session.User.OutputDirectory)), "h3studio", "storyboards");

    static void PlanLog(Plan plan, string message)
    {
        Logs.Info($"[H3 Planner {plan.ID}] {message}");
        lock (plan)
        {
            plan.Log.Add($"{DateTimeOffset.Now:HH:mm:ss} {message}");
        }
    }

    public static async Task RunPlan(Plan plan, int minSeconds, int maxSeconds)
    {
        try
        {
            CancellationToken cancel = plan.Cancel.Token;
            bool userOutline = plan.Outline.Count > 0;
            int segmentCount = userOutline ? plan.Outline.Count : Math.Clamp((int)Math.Round(plan.TotalSeconds / 20.0), 1, 10);
            plan.Steps = segmentCount + 1;
            PlanLog(plan, userOutline ? $"Expanding your outline ({segmentCount} segments) with {plan.Model}..." : $"Writing outline ({segmentCount} segments) with {plan.Model}...");
            (JObject outline, int tokens, double tps) = await WriteOutline(plan, segmentCount, null, cancel);
            if (!userOutline)
            {
                // The topic is the only spec: make sure every event in it made it into the outline, in order, before writing shots.
                string problem = await CheckCoverage(plan, outline, cancel);
                if (problem is not null)
                {
                    PlanLog(plan, $"Outline misses part of the topic ({problem}); rewriting it.");
                    (outline, tokens, tps) = await WriteOutline(plan, segmentCount, problem, cancel);
                    string still = await CheckCoverage(plan, outline, cancel);
                    PlanLog(plan, still is null ? "Outline now covers the topic." : $"Outline still misses: {still}.");
                }
            }
            else
            {
                JArray written = outline["segments"] as JArray ?? [];
                int given = plan.Outline.Sum(o => o.Seconds);
                int open = plan.Outline.Count(o => o.Seconds <= 0);
                int share = open == 0 ? 0 : Math.Max(1, (plan.TotalSeconds - given) / open);
                JArray fixedSegments = [];
                for (int k = 0; k < plan.Outline.Count; k++)
                {
                    JObject seg = k < written.Count && written[k] is JObject w ? w : new JObject() { ["scene_en"] = plan.Outline[k].Text, ["cut"] = false };
                    seg["scene_zh"] = plan.Outline[k].Text;
                    seg["seconds"] = plan.Outline[k].Seconds > 0 ? plan.Outline[k].Seconds : share;
                    fixedSegments.Add(seg);
                }
                outline["segments"] = fixedSegments;
                plan.TotalSeconds = fixedSegments.Sum(x => x["seconds"].Value<int>());
            }
            // Fields the user wrote in English are kept word for word; other languages come back translated (and completed) from the outline call.
            static bool English(string text) => text.Length > 0 && !Regex.IsMatch(text, @"\p{IsCJKUnifiedIdeographs}|\p{IsHiragana}|\p{IsKatakana}|\p{IsHangulSyllables}");
            if (English(plan.Character)) outline["character"] = plan.Character;
            if (English(plan.Style)) outline["style"] = plan.Style;
            if (English(plan.Audio)) outline["audio"] = plan.Audio;
            PlanLog(plan, $"Outline done: {tokens} tokens at {tps:0.0} tokens/s.");
            plan.Step = 1;
            JArray segments = outline["segments"] as JArray ?? [];
            int declared = Math.Max(1, segments.Sum(s => Math.Max(1, s["seconds"]?.Value<int>() ?? 1)));
            string character = CleanEnglish($"{outline["character"]}");
            string style = CleanEnglish($"{outline["style"]}");
            string story = string.Join(" -> ", segments.Select(s => CleanEnglish($"{s["scene_en"]}")));
            JArray shots = [];
            double average = (minSeconds + maxSeconds) / 2.0;
            for (int i = 0; i < segments.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                JObject segment = (JObject)segments[i];
                double seconds = Math.Max(1, segment["seconds"]?.Value<int>() ?? 1) * plan.TotalSeconds / (double)declared;
                segment["seconds"] = (int)Math.Round(seconds);
                int count = Math.Max(1, (int)Math.Round(seconds / average));
                bool cut = i > 0 && (segment["cut"]?.Value<bool>() ?? false);
                string previous = shots.Count == 0 ? "(this is the first segment)" : string.Join("\n", shots.Skip(Math.Max(0, shots.Count - 2)).Select(s => $"- {s["action"]}"));
                string startStill = shots.Count == 0 ? CleanEnglish($"{outline["start_frame"]}") : $"{shots[^1]["end_frame"]}";
                (JObject batch, tokens, tps) = await Chat(plan.Model,
                    $"""
                    Character (fixed, do not restate it): {character}
                    Style: {style}
                    Whole story: {story}
                    Write segment {i + 1}/{segments.Count}: {CleanEnglish($"{segment["scene_en"]}")} ({CleanText($"{segment["scene_zh"]}")}), about {Math.Round(seconds)} seconds, as exactly {count} shots of {minSeconds}-{maxSeconds} seconds. Together the shots must show everything this segment names, in that order.
                    Previous shots:
                    {previous}
                    The first shot starts from this still image: {startStill}
                    {(cut ? "Although the place changes, the first shot must still begin from that still: make it a transition in which she leaves it and arrives in the new place (walking out, around a corner, through a door), so its end_frame is in the new place with the same posture." : "The first shot continues directly from that still.")}
                    Each shot's end_frame changes at most one of place or posture compared with the still it starts from. In action, call the character "she", "he" or "the woman"/"the man" and describe only movement, pose, expression and surroundings, 2-3 sentences; do not repeat any previous action. camera: shot size, angle and movement in one short English phrase. end_frame: one English sentence for the final still image, without restating the character. scene_zh: one short Traditional Chinese sentence summarizing the shot.
                    """, ShotsSchema(count, minSeconds, maxSeconds), 5120, cancel);
                int index = 0;
                foreach (JObject shot in (batch["shots"] as JArray ?? []).OfType<JObject>())
                {
                    shots.Add(new JObject()
                    {
                        ["seconds"] = Math.Clamp(shot["seconds"]?.Value<int>() ?? minSeconds, minSeconds, maxSeconds),
                        ["chain"] = !(index == 0 && cut),
                        ["scene_zh"] = CleanText($"{shot["scene_zh"]}"),
                        ["action"] = CleanEnglish($"{shot["action"]}"),
                        ["camera"] = CleanEnglish($"{shot["camera"]}"),
                        ["end_frame"] = CleanEnglish($"{shot["end_frame"]}"),
                        ["action_zh"] = CleanText($"{shot["action_zh"]}"),
                        ["camera_zh"] = CleanText($"{shot["camera_zh"]}"),
                        ["end_frame_zh"] = CleanText($"{shot["end_frame_zh"]}")
                    });
                    index++;
                }
                plan.Step = i + 2;
                PlanLog(plan, $"Segment {i + 1}/{segments.Count}: {index} shots, {tokens} tokens at {tps:0.0} tokens/s.");
            }
            if (shots.Count > 0)
            {
                shots[0]["chain"] = true;
            }
            plan.Storyboard = new JObject()
            {
                ["title"] = CleanText($"{outline["title"]}"),
                ["topic"] = plan.Topic,
                ["character"] = character,
                ["style"] = style,
                ["start_frame"] = CleanEnglish($"{outline["start_frame"]}"),
                ["audio"] = CleanEnglish($"{outline["audio"]}"),
                ["segments"] = segments,
                ["shots"] = shots
            };
            List<(int Shot, int Like)> repeats = FindRepeats(shots);
            if (repeats.Count > 0)
            {
                plan.Steps += 1;
                PlanLog(plan, $"Rewriting {repeats.Count} repeated shot(s): {string.Join(", ", repeats.Select(r => $"{r.Shot + 1} (like {r.Like + 1})"))}.");
                foreach ((int shot, int like) in repeats)
                {
                    cancel.ThrowIfCancellationRequested();
                    try
                    {
                        shots[shot] = await RewriteOne(plan.Storyboard, shot, $"This shot repeats shot {like + 1}. Give it a clearly different action and framing while keeping the story moving.", plan.Model, cancel);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        PlanLog(plan, $"Could not rewrite shot {shot + 1}: {ex.Message}");
                    }
                }
                plan.Step = plan.Steps;
            }
            for (int round = 1; round <= 2; round++)
            {
                cancel.ThrowIfCancellationRequested();
                List<ShotCheck> jumps;
                try
                {
                    List<ShotCheck> checks = await CheckContinuity(plan.Storyboard, plan.Model, cancel);
                    // Rewrites can bring back an action a neighbouring shot already has, so repeats are checked every round too.
                    foreach ((int shot, int like) in FindRepeats(shots))
                    {
                        ShotCheck check = checks.FirstOrDefault(c => c.Shot == shot);
                        if (check is null)
                        {
                            check = new ShotCheck() { Shot = shot, Reachable = true, ShowsCharacter = true, OthersDescribed = true, PropsOk = true };
                            checks.Add(check);
                        }
                        check.RepeatOf = like;
                        check.Problems.Add($"repeats shot {like + 1}");
                    }
                    jumps = [.. checks.Where(j => j.NeedsFix).OrderBy(j => j.Shot)];
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    PlanLog(plan, $"Continuity check failed: {ex.Message}");
                    break;
                }
                if (jumps.Count == 0)
                {
                    PlanLog(plan, round == 1 ? "Shot check: no problems." : "Shot check: all problems fixed.");
                    break;
                }
                if (round == 2)
                {
                    PlanLog(plan, $"Shot check: {jumps.Count} shot(s) still have problems after rewriting: {string.Join(" | ", jumps.Select(j => $"{j.Shot + 1}: {j.Reason}"))}.");
                    break;
                }
                plan.Steps += 1;
                PlanLog(plan, $"Rewriting {jumps.Count} shot(s): {string.Join(" | ", jumps.Select(j => $"{j.Shot + 1}: {j.Reason}"))}.");
                foreach (ShotCheck jump in jumps)
                {
                    cancel.ThrowIfCancellationRequested();
                    try
                    {
                        shots[jump.Shot] = await RewriteOne(plan.Storyboard, jump.Shot, FixHint(jump), plan.Model, cancel);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        PlanLog(plan, $"Could not rewrite shot {jump.Shot + 1}: {ex.Message}");
                    }
                }
                plan.Step = plan.Steps;
            }
            plan.SavedAs = SaveStoryboardFile(plan.Session, plan.Storyboard, $"plan_{plan.ID}");
            plan.State = "done";
            PlanLog(plan, $"Done: {shots.Count} shots, {shots.Sum(s => s["seconds"].Value<int>())} seconds. Saved as {plan.SavedAs}.");
        }
        catch (OperationCanceledException)
        {
            plan.State = "cancelled";
            PlanLog(plan, "Cancelled.");
        }
        catch (Exception ex)
        {
            plan.State = "failed";
            plan.Error = ex.Message;
            PlanLog(plan, $"Failed: {ex.Message}");
        }
    }

    /// <summary>Writes the outline (title, character, style, audio, start_frame, segments). With a user outline the segments are the user's lines,
    /// translated and kept in order; with a user character it is translated and completed instead of invented. feedback is a coverage problem to fix.</summary>
    static async Task<(JObject, int, double)> WriteOutline(Plan plan, int segmentCount, string feedback, CancellationToken cancel)
    {
        bool userOutline = plan.Outline.Count > 0;
        JObject schema = (JObject)OutlineSchema.DeepClone();
        schema["properties"]["segments"]["minItems"] = segmentCount;
        schema["properties"]["segments"]["maxItems"] = segmentCount;
        static string given(string label, string value) => value.Length == 0 ? "" : $"The user wrote the {label} (keep every detail; if it is not in English translate it faithfully): {value}\n";
        string segmentsSpec = userOutline
            ? $"""
              The user's outline, exactly {segmentCount} segments in this order (keep them; do not add, merge, drop or reorder):
              {string.Join("\n", plan.Outline.Select((o, k) => $"{k + 1}. {o.Text}"))}
              scene_en: each line in English as a concrete visible place and event. scene_zh: the user's line as written. seconds: any value (fixed later).
              """
            : $"""
              Total length: {plan.TotalSeconds} seconds. Split it into exactly {segmentCount} segments whose seconds add up to {plan.TotalSeconds}; each segment is a distinct place or moment of one continuous story.
              Cover every event the topic mentions, in the topic's order, and end where the topic ends; never return to an earlier place unless the topic does.
              """;
        return await Chat(plan.Model,
            $"""
            Topic (may be in Chinese): {(plan.Topic.Length > 0 ? plan.Topic : "(see the outline)")}
            {segmentsSpec}
            {given("character", plan.Character)}{given("style", plan.Style)}{given("audio", plan.Audio)}character: the main recurring subject, reused word for word in every shot, 35-55 words. For a person state exact age, ethnicity, face, hair length + color + style, body type, and the complete outfit with colors, shoes and the bag or accessories. Keep every detail the topic or the user gives; choose concrete details only for what they leave open. No vague words like "flowing hair" or "stylish dress".
            style: visual style and lighting for the whole video, one sentence. audio: ambient sound for the whole video, one sentence.
            start_frame: the opening still image of the first segment (pose, place, light, framing, medium shot or wider), one English sentence, without restating the character.
            cut: false when the subject can move on screen from the previous segment into this one (walking, turning a corner, stepping through a door); prefer false. true only for a jump in time that cannot be walked.
            {(feedback is null ? "" : $"Your previous outline had this problem, fix it: {feedback}")}
            """, schema, 2048, cancel);
    }

    /// <summary>Checks that an outline written from a topic covers the topic's events in order. Returns a description of what is missing or out of order, or null.</summary>
    static async Task<string> CheckCoverage(Plan plan, JObject outline, CancellationToken cancel)
    {
        JArray segments = outline["segments"] as JArray ?? [];
        JObject schema = JObject.Parse("""
            {"type":"object","properties":{"events":{"type":"array","items":{"type":"object","properties":{"event":{"type":"string"},"segment":{"type":"integer"}},"required":["event","segment"]}}},"required":["events"]}
            """);
        try
        {
            (JObject result, _, _) = await Chat(plan.Model,
                $"""
                Topic: {plan.Topic}
                Outline segments:
                {string.Join("\n", segments.Select((x, k) => $"{k + 1}. {x["scene_en"]} ({x["scene_zh"]})"))}
                List every distinct event or place the topic mentions, in the topic's order (short English phrase each), and for each give the number of the segment that shows it, or 0 if no segment does.
                """, schema, 1024, cancel, 0);
            List<(string Event, int Segment)> events = [.. (result["events"] as JArray ?? []).Select(e => ($"{e["event"]}", e["segment"]?.Value<int>() ?? 0))];
            List<string> problems = [];
            string missing = string.Join(", ", events.Where(e => e.Segment <= 0).Select(e => e.Event));
            if (missing.Length > 0)
            {
                problems.Add($"missing: {missing}");
            }
            List<(string Event, int Segment)> shown = [.. events.Where(e => e.Segment > 0)];
            for (int k = 1; k < shown.Count; k++)
            {
                if (shown[k].Segment < shown[k - 1].Segment)
                {
                    problems.Add($"out of order: \"{shown[k].Event}\" (segment {shown[k].Segment}) comes after \"{shown[k - 1].Event}\" (segment {shown[k - 1].Segment})");
                }
            }
            return problems.Count == 0 ? null : string.Join("; ", problems);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            PlanLog(plan, $"Coverage check failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Parses a user outline: one segment per line, optionally "20 | text" or "20s | text" for its length.</summary>
    public static List<(int Seconds, string Text)> ParseOutline(string text)
    {
        List<(int, string)> lines = [];
        foreach (string raw in (text ?? "").Split('\n'))
        {
            string line = raw.Trim().TrimStart('-', '*', '•').Trim();
            if (line.Length == 0)
            {
                continue;
            }
            Match m = Regex.Match(line, @"^(\d+)\s*(?:s|秒)?\s*[|｜]\s*(.+)$");
            lines.Add(m.Success ? (int.Parse(m.Groups[1].Value), m.Groups[2].Value.Trim()) : (0, line));
        }
        return lines;
    }

    static string SafeName(string name) => Regex.Replace(name ?? "", @"[^\w\-]+", "_").Trim('_') is string s && s.Length > 0 ? s[..Math.Min(s.Length, 80)] : $"storyboard_{DateTimeOffset.Now:yyyyMMdd-HHmmss}";

    public static string SaveStoryboardFile(Session session, JObject storyboard, string name)
    {
        string dir = StoryboardsDir(session);
        Directory.CreateDirectory(dir);
        string file = SafeName(name);
        File.WriteAllText(Path.Combine(dir, $"{file}.json"), storyboard.ToString(Formatting.Indented));
        return file;
    }

    [API.APIDescription("Starts writing a storyboard with the local LLM. Poll H3StudioPlanStatus.", "\"plan_id\": \"...\"")]
    public static async Task<JObject> H3StudioPlanStart(Session session,
        [API.APIParameter("What the video is about, any language.")] string topic,
        [API.APIParameter("Target total length in seconds.")] int total_seconds = 60,
        [API.APIParameter("Shortest shot in seconds (MiniMax-H3: 4 or more).")] int shot_min = 4,
        [API.APIParameter("Longest shot in seconds.")] int shot_max = 8,
        [API.APIParameter("LLM model name (GGUF file name without .gguf); empty for the default in llm.json.")] string model = "",
        [API.APIParameter("Optional character description written by the user: English is kept word for word, other languages are translated and completed.")] string character = "",
        [API.APIParameter("Optional style, same handling as character.")] string style = "",
        [API.APIParameter("Optional ambient audio, same handling as character.")] string audio = "",
        [API.APIParameter("Optional outline: one segment per line in order, optionally \"20 | text\" for its seconds. When given, the segments follow it exactly.")] string outline = "")
    {
        List<(int Seconds, string Text)> outlineLines = ParseOutline(outline);
        if (string.IsNullOrWhiteSpace(topic) && outlineLines.Count == 0)
        {
            return new JObject() { ["error"] = "Topic and outline are both empty." };
        }
        if (outlineLines.Count > 30)
        {
            return new JObject() { ["error"] = "The outline has more than 30 lines." };
        }
        shot_min = Math.Clamp(shot_min, 2, 15);
        shot_max = Math.Clamp(shot_max, shot_min, 15);
        Plan plan = new()
        {
            ID = $"{DateTimeOffset.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}",
            UserID = session.User.UserID,
            Topic = (topic ?? "").Trim(),
            Character = CleanText(character),
            Style = CleanText(style),
            Audio = CleanText(audio),
            Outline = [.. outlineLines.Select(o => (o.Seconds > 0 ? Math.Clamp(o.Seconds, shot_min, 600) : 0, o.Text))],
            TotalSeconds = Math.Clamp(total_seconds, shot_min, 3600),
            Model = string.IsNullOrWhiteSpace(model) ? LoadSettings().default_model : model,
            Session = session
        };
        Plans[plan.ID] = plan;
        _ = Utilities.RunCheckedTask(() => RunPlan(plan, shot_min, shot_max));
        return new JObject() { ["plan_id"] = plan.ID };
    }

    [API.APIDescription("Progress of a storyboard writing job; includes the storyboard when done.", "\"plan\": {...}")]
    public static async Task<JObject> H3StudioPlanStatus(Session session, [API.APIParameter("The plan ID.")] string plan_id)
    {
        if (!Plans.TryGetValue(plan_id, out Plan plan) || plan.UserID != session.User.UserID)
        {
            return new JObject() { ["error"] = "No such plan." };
        }
        return new JObject() { ["plan"] = JObject.FromObject(plan) };
    }

    [API.APIDescription("Cancels a storyboard writing job.", "\"success\": true")]
    public static async Task<JObject> H3StudioPlanCancel(Session session, [API.APIParameter("The plan ID.")] string plan_id)
    {
        if (!Plans.TryGetValue(plan_id, out Plan plan) || plan.UserID != session.User.UserID)
        {
            return new JObject() { ["error"] = "No such plan." };
        }
        plan.Cancel.Cancel();
        return new JObject() { ["success"] = true };
    }

    [API.APIDescription("Rewrites one shot of a storyboard with the local LLM.", "\"shot\": {...}")]
    public static async Task<JObject> H3StudioRewriteShot(Session session,
        [API.APIParameter("Body: storyboard (object), index (shot index), hint (optional instruction), model (optional).")] JObject raw)
    {
        if (raw["storyboard"] is not JObject storyboard || storyboard["shots"] is not JArray shots)
        {
            return new JObject() { ["error"] = "storyboard.shots is required." };
        }
        int index = raw["index"]?.Value<int>() ?? -1;
        if (index < 0 || index >= shots.Count)
        {
            return new JObject() { ["error"] = "Bad shot index." };
        }
        try
        {
            return new JObject() { ["shot"] = await RewriteOne(storyboard, index, $"{raw["hint"]}", $"{raw["model"]}", CancellationToken.None) };
        }
        catch (Exception ex)
        {
            return new JObject() { ["error"] = ex.Message };
        }
    }

    /// <summary>Rewrites one shot with the LLM, keeping its length and chain flag; the hint says what to change.</summary>
    public static async Task<JObject> RewriteOne(JObject storyboard, int index, string hint, string model, CancellationToken cancel)
    {
        JArray shots = (JArray)storyboard["shots"];
        JObject old = (JObject)shots[index];
        int seconds = Math.Clamp(old["seconds"]?.Value<int>() ?? 6, 2, 15);
        string around(int i) => i < 0 || i >= shots.Count ? "(none)" : $"{shots[i]["action"]} {shots[i]["prompt"]}".Trim();
        string endOf(int i) => i < 0 ? $"{storyboard["start_frame"]}" : i >= shots.Count ? "" : $"{shots[i]["end_frame"]}";
        (JObject result, _, _) = await Chat(model,
            $"""
            Character (fixed, do not restate it): {storyboard["character"]}
            Style: {storyboard["style"]}
            Rewrite shot {index + 1} of {shots.Count} as exactly 1 shot of {seconds} seconds.
            Previous shot: {around(index - 1)}
            It starts from this still image: {(endOf(index - 1).Length > 0 ? endOf(index - 1) : "(not given)")}
            Current shot: {around(index)}
            Next shot: {around(index + 1)}
            Instruction: {(string.IsNullOrWhiteSpace(hint) ? "make it more vivid and different from the neighbouring shots while keeping continuity" : hint)}
            In action, call the character "she", "he" or "the woman"/"the man", 2-3 sentences. camera: shot size, angle and movement in one short English phrase. end_frame: one English sentence for the final still image, consistent with the next shot; compared with the starting still it changes at most one of place or posture. scene_zh: one short Traditional Chinese sentence.
            """, ShotsSchema(1, seconds, seconds), 1792, cancel);
        JObject shot = (JObject)result["shots"][0];
        return new JObject()
        {
            ["seconds"] = seconds,
            ["chain"] = old["chain"] ?? true,
            ["scene_zh"] = CleanText($"{shot["scene_zh"]}"),
            ["action"] = CleanEnglish($"{shot["action"]}"),
            ["camera"] = CleanEnglish($"{shot["camera"]}"),
            ["end_frame"] = CleanEnglish($"{shot["end_frame"]}"),
            ["action_zh"] = CleanText($"{shot["action_zh"]}"),
            ["camera_zh"] = CleanText($"{shot["camera_zh"]}"),
            ["end_frame_zh"] = CleanText($"{shot["end_frame_zh"]}")
        };
    }

    /// <summary>One shot's check: what the LLM read from its start still, action and end_frame, and the problems the rules find.
    /// A jump is a take that cannot fit the shot, a move "far away", or a change of posture together with a move across the room or street;
    /// standing up from a bench and walking a few steps is animated fine, sitting on a bench then standing on another street is cross-faded.</summary>
    public class ShotCheck
    {
        public int Shot;
        public bool Reachable, ShowsCharacter, OthersDescribed, PropsOk;
        public string Distance;
        public string StartPose, EndPose;
        public int StartPeople, EndPeople;
        /// <summary>True when the start still and end_frame cannot be one take, or change both place and posture.</summary>
        public bool Jump;
        /// <summary>Index of an earlier shot with nearly the same action, or -1.</summary>
        public int RepeatOf = -1;
        public List<string> Problems = [];
        public bool NeedsFix => Problems.Count > 0;
        public string Reason => string.Join("; ", Problems);
    }

    /// <summary>The rewrite instruction for a shot that failed the check.</summary>
    static string FixHint(ShotCheck check)
    {
        List<string> fixes = [];
        if (check.Jump)
        {
            fixes.Add("It jumps too far: make it one continuous take that begins exactly at the starting still image. Either she walks somewhere close in the same posture, or she sits down / stands up where she is and the walking is left to the next shot.");
        }
        if (!check.ShowsCharacter)
        {
            fixes.Add("Its end_frame does not show her: frame her face or figure (medium shot or wider), not hands, objects, food or a screen, and match the camera to that framing.");
        }
        if (!check.OthersDescribed)
        {
            fixes.Add("Another person is mentioned without a description: either remove them, or describe them fully (gender, age, hair, clothing) everywhere they appear.");
        }
        if (check.RepeatOf >= 0)
        {
            fixes.Add($"Its action nearly repeats shot {check.RepeatOf + 1}: give it a clearly different action and framing while keeping the story moving.");
        }
        if (!check.PropsOk)
        {
            fixes.Add("Its props do not follow from the starting still: keep every item she holds or carries in the same hand or on the same shoulder unless the action shows her moving it.");
        }
        return string.Join(" ", fixes);
    }

    static readonly string[] Distances = ["same spot", "a few steps", "across the room or street", "far away"];

    static readonly string[] Poses = ["standing", "walking", "sitting", "lying", "kneeling", "other"];

    /// <summary>Posture groups: standing and walking are the same group (she can walk off); "other" never counts as a change.</summary>
    static string PoseGroup(string pose) => pose switch { "standing" or "walking" => "upright", _ => pose };

    /// <summary>Asks the LLM to describe each shot's start still and end_frame (place, posture, people), then flags: a jump (cannot be one
    /// continuous take, or changes both place and posture; keyframe mode interpolates every shot from start still to end_frame, and video models,
    /// Sulphur-3 especially, cross-fade such jumps into a translucent double of the person), an end_frame that does not show her (an insert of
    /// hands or objects cannot carry the character into the next keyframe), and other people mentioned without a full description.</summary>
    public static async Task<List<ShotCheck>> CheckContinuity(JObject storyboard, string model, CancellationToken cancel)
    {
        JArray shots = storyboard["shots"] as JArray ?? [];
        if (shots.Count == 0)
        {
            return [];
        }
        StringBuilder list = new();
        for (int i = 0; i < shots.Count; i++)
        {
            string start = i == 0 ? $"{storyboard["start_frame"]}" : $"{shots[i - 1]["end_frame"]}";
            list.AppendLine($"Shot {i + 1} ({shots[i]["seconds"]} s). START: {start} | ACTION: {shots[i]["action"]} {shots[i]["prompt"]} | END: {shots[i]["end_frame"]}");
        }
        JObject item = JObject.Parse("""
            {"type":"object","properties":{"shot":{"type":"integer"},"start_place":{"type":"string"},"end_place":{"type":"string"},"distance":{"type":"string"},
             "reachable":{"type":"boolean"},"start_pose":{"type":"string"},"end_pose":{"type":"string"},"start_people":{"type":"integer"},"end_people":{"type":"integer"},
             "end_shows_her":{"type":"boolean"},"others_described":{"type":"boolean"},"props_ok":{"type":"boolean"}},
             "required":["shot","start_place","end_place","distance","reachable","start_pose","end_pose","start_people","end_people","end_shows_her","others_described","props_ok"]}
            """);
        item["properties"]["distance"]["enum"] = new JArray(Distances);
        item["properties"]["start_pose"]["enum"] = new JArray(Poses);
        item["properties"]["end_pose"]["enum"] = new JArray(Poses);
        JObject schema = new() { ["type"] = "object", ["properties"] = new JObject() { ["checks"] = new JObject() { ["type"] = "array", ["minItems"] = shots.Count, ["maxItems"] = shots.Count, ["items"] = item } }, ["required"] = new JArray("checks") };
        (JObject result, _, _) = await Chat(model,
            $"""
            Check the continuity of this storyboard for a video model that animates each shot from its START still image to its END still image in one unbroken take.
            {list}
            For every shot, in order: start_place and end_place (a few words each); distance between them ("same spot", "a few steps" such as from a bench to the path beside it, "across the room or street", "far away" such as another street or district); reachable (true if the camera can follow her from START to END in one continuous take of that length, false if it would need a cut, a time jump or travel that cannot fit); start_pose and end_pose of the main character; start_people and end_people (how many other people are clearly visible); end_shows_her (true if END shows the main character recognizably, her face or most of her body, false if it frames only hands, an object, food, a screen or scenery); others_described (true if every other person in ACTION or END is described with gender, age and clothing, or there is nobody else; false for bare words like "the man", "a vendor", "staff", "people"); props_ok (false if a bag, cup or other item she holds or carries in START is gone, appears from nowhere, or changes hand or shoulder in END without ACTION showing it).
            """, schema, 200 + 160 * shots.Count, cancel, 0);
        List<ShotCheck> jumps = [];
        foreach (JObject check in (result["checks"] as JArray ?? []).OfType<JObject>())
        {
            int index = (check["shot"]?.Value<int>() ?? 0) - 1;
            if (index < 0 || index >= shots.Count || jumps.Any(j => j.Shot == index))
            {
                continue;
            }
            ShotCheck jump = new()
            {
                Shot = index,
                Distance = Distances.Contains($"{check["distance"]}") ? $"{check["distance"]}" : "same spot",
                Reachable = check["reachable"]?.Value<bool>() ?? true,
                StartPose = $"{check["start_pose"]}",
                EndPose = $"{check["end_pose"]}",
                StartPeople = check["start_people"]?.Value<int>() ?? 0,
                EndPeople = check["end_people"]?.Value<int>() ?? 0,
                ShowsCharacter = check["end_shows_her"]?.Value<bool>() ?? true,
                OthersDescribed = check["others_described"]?.Value<bool>() ?? true,
                PropsOk = check["props_ok"]?.Value<bool>() ?? true
            };
            bool poseChange = jump.StartPose != "other" && jump.EndPose != "other" && PoseGroup(jump.StartPose) != PoseGroup(jump.EndPose);
            if (!jump.Reachable)
            {
                jump.Jump = true;
                jump.Problems.Add($"jump: {check["start_place"]} -> {check["end_place"]} cannot be one continuous take");
            }
            else if (jump.Distance == "far away" || (poseChange && jump.Distance == "across the room or street"))
            {
                jump.Jump = true;
                jump.Problems.Add($"jump: {jump.StartPose} at {check["start_place"]} -> {jump.EndPose} at {check["end_place"]}");
            }
            if (!jump.ShowsCharacter)
            {
                jump.Problems.Add("end frame does not show her");
            }
            if (!jump.OthersDescribed)
            {
                jump.Problems.Add("another person is not fully described");
            }
            if (!jump.PropsOk)
            {
                jump.Problems.Add("props do not follow from the previous shot");
            }
            jumps.Add(jump);
        }
        return [.. jumps.OrderBy(j => j.Shot)];
    }

    [API.APIDescription("Checks a storyboard's continuity with the local LLM: for each shot, whether its start still and end_frame can be one continuous take.", "\"checks\": [...]")]
    public static async Task<JObject> H3StudioCheckContinuity(Session session, [API.APIParameter("Body: storyboard (object), model (optional).")] JObject raw)
    {
        if (raw["storyboard"] is not JObject storyboard)
        {
            return new JObject() { ["error"] = "storyboard is required." };
        }
        try
        {
            string model = $"{raw["model"]}";
            return new JObject() { ["checks"] = JArray.FromObject(await CheckContinuity(storyboard, string.IsNullOrWhiteSpace(model) ? LoadSettings().default_model : model, CancellationToken.None)) };
        }
        catch (Exception ex)
        {
            return new JObject() { ["error"] = ex.Message };
        }
    }

    static readonly HashSet<string> StopWords = ["the", "a", "an", "she", "he", "her", "his", "and", "of", "to", "in", "on", "at", "with", "as", "is", "into", "from", "woman", "man", "her", "while", "by", "for", "it", "its", "then", "up", "out"];

    static HashSet<string> Words(string text) => [.. Regex.Matches((text ?? "").ToLowerInvariant(), "[a-z]+").Select(m => m.Value).Where(w => w.Length > 2 && !StopWords.Contains(w))];

    /// <summary>Shots whose action is nearly the same as an earlier shot within the last four (word overlap, Jaccard 0.5 or more).</summary>
    public static List<(int Shot, int Like)> FindRepeats(JArray shots)
    {
        List<(int, int)> found = [];
        List<HashSet<string>> words = [.. shots.Select(s => Words($"{s["action"]}"))];
        for (int i = 1; i < words.Count; i++)
        {
            for (int j = Math.Max(0, i - 4); j < i; j++)
            {
                int union = words[i].Union(words[j]).Count();
                if (union > 0 && words[i].Intersect(words[j]).Count() / (double)union >= 0.5 && !found.Any(f => f.Item1 == j))
                {
                    found.Add((i, j));
                    break;
                }
            }
        }
        return found;
    }

    [API.APIDescription("Returns the final video prompt for each shot of a storyboard (preview of what will be sent).", "\"prompts\": [...]")]
    public static async Task<JObject> H3StudioComposePrompts(Session session, [API.APIParameter("Body: storyboard (object).")] JObject raw)
    {
        if (raw["storyboard"] is not JObject storyboard)
        {
            return new JObject() { ["error"] = "storyboard is required." };
        }
        return new JObject() { ["prompts"] = new JArray((storyboard["shots"] as JArray ?? []).OfType<JObject>().Select(s => ComposePrompt(storyboard, s))) };
    }

    [API.APIDescription("Saves a storyboard to Output/{user}/h3studio/storyboards.", "\"name\": \"...\"")]
    public static async Task<JObject> H3StudioSaveStoryboard(Session session, [API.APIParameter("Body: storyboard (object), name (optional).")] JObject raw)
    {
        if (raw["storyboard"] is not JObject storyboard)
        {
            return new JObject() { ["error"] = "storyboard is required." };
        }
        string name = $"{raw["name"]}".Trim();
        return new JObject() { ["name"] = SaveStoryboardFile(session, storyboard, name.Length > 0 ? name : $"{storyboard["title"]}_{DateTimeOffset.Now:yyyyMMdd-HHmmss}") };
    }

    [API.APIDescription("Lists saved storyboards (newest first), or loads one when name is given.", "\"storyboards\": [...]")]
    public static async Task<JObject> H3StudioListStoryboards(Session session, [API.APIParameter("Optional name to load.")] string name = "")
    {
        string dir = StoryboardsDir(session);
        if (!string.IsNullOrWhiteSpace(name))
        {
            string file = Path.Combine(dir, $"{SafeName(name)}.json");
            return File.Exists(file) ? new JObject() { ["storyboard"] = JObject.Parse(File.ReadAllText(file)) } : new JObject() { ["error"] = "No such storyboard." };
        }
        if (!Directory.Exists(dir))
        {
            return new JObject() { ["storyboards"] = new JArray() };
        }
        return new JObject() { ["storyboards"] = new JArray(new DirectoryInfo(dir).GetFiles("*.json").OrderByDescending(f => f.LastWriteTime).Take(50).Select(f => new JObject()
        {
            ["name"] = Path.GetFileNameWithoutExtension(f.Name),
            ["modified"] = f.LastWriteTime.ToString("yyyy-MM-dd HH:mm")
        })) };
    }

    [API.APIDescription("Translates storyboard fields between English (what the video model reads) and Traditional Chinese (what the user checks), keeping the meaning exact.", "\"texts\": {key: translated}")]
    public static async Task<JObject> H3StudioTranslate(Session session,
        [API.APIParameter("Body: texts (object of key -> text), to (\"en\" or \"zh\"), context (optional: character/scene, to keep names and details consistent), model (optional).")] JObject raw)
    {
        if (raw["texts"] is not JObject texts || texts.Count == 0)
        {
            return new JObject() { ["error"] = "texts is required." };
        }
        bool toEnglish = $"{raw["to"]}" != "zh";
        List<JProperty> fields = [.. texts.Properties().Where(p => $"{p.Value}".Trim().Length > 0)];
        if (fields.Count == 0)
        {
            return new JObject() { ["texts"] = new JObject() };
        }
        JObject properties = [];
        foreach (JProperty field in fields)
        {
            properties[field.Name] = new JObject() { ["type"] = "string" };
        }
        JObject schema = new() { ["type"] = "object", ["properties"] = properties, ["required"] = new JArray(fields.Select(f => f.Name)) };
        string list = string.Join("\n", fields.Select(f => $"{f.Name}: {CleanText($"{f.Value}")}"));
        string context = CleanText($"{raw["context"]}");
        int sourceChars = fields.Sum(f => $"{f.Value}".Length);
        // Chinese -> English roughly doubles the tokens; a cut-off reply is unparseable JSON, so leave plenty of room and retry once warmer.
        int maxTokens = Math.Clamp(400 + sourceChars * 4, 600, 4096);
        string lastError = "";
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                (JObject result, _, _) = await Chat($"{raw["model"]}",
                    $"""
                    Translate each field below into {(toEnglish ? "English for an AI video model: concrete, visual, present tense; call the character \"she\", \"he\" or \"the woman\"/\"the man\" as the source does; no Chinese characters" : "Traditional Chinese (Taiwan usage), natural and concise. Write every output in Chinese characters even when the source is English camera or film jargon (wide shot = 遠景, close-up = 特寫, dolly in = 推軌前進); never copy the English")}.
                    Keep the meaning exactly: same people, places, props, hands, poses, camera terms and order of events. Add nothing, drop nothing, say each thing once; the translation is about as long as its source.
                    {(context.Length > 0 ? $"Context (do not translate, only for consistent wording): {context}\n" : "")}Fields:
                    {list}
                    """, schema, maxTokens, CancellationToken.None, attempt == 0 ? 0.2 : 0.6, TranslatorPrompt);
                JObject output = [];
                foreach (JProperty field in fields)
                {
                    string text = toEnglish ? CleanEnglish($"{result[field.Name]}") : CleanText($"{result[field.Name]}");
                    // The wrong language back (copied source, or Chinese left in the English) counts as a failed attempt.
                    bool hasCjk = Regex.IsMatch(text, @"\p{IsCJKUnifiedIdeographs}");
                    if (text.Length == 0 || hasCjk == toEnglish)
                    {
                        throw new InvalidOperationException($"field '{field.Name}' came back {(text.Length == 0 ? "empty" : toEnglish ? "with Chinese in it" : "without Chinese")}");
                    }
                    // English runs about 3x the characters of Chinese, Chinese about a third of English: far longer means the model made things up.
                    int sourceLength = $"{field.Value}".Trim().Length;
                    if (text.Length > (toEnglish ? 6 : 2) * sourceLength + 40)
                    {
                        throw new InvalidOperationException($"field '{field.Name}' came back {text.Length} characters long for a {sourceLength}-character source");
                    }
                    output[field.Name] = text;
                }
                return new JObject() { ["texts"] = output };
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
                Logs.Warning($"[H3 Studio] Translation attempt {attempt + 1} failed: {ex.Message}");
            }
        }
        return new JObject() { ["error"] = $"Gemma could not translate this field: {lastError}" };
    }

    [API.APIDescription("Lists the models the local LLM server offers.", "\"models\": [...], \"default\": \"...\"")]
    public static async Task<JObject> H3StudioLlmModels(Session session)
    {
        LlmSettings settings = LoadSettings();
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, $"{settings.url.TrimEnd('/')}/v1/models");
            if (!string.IsNullOrWhiteSpace(settings.api_key))
            {
                request.Headers.Authorization = new("Bearer", settings.api_key);
            }
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
            using HttpResponseMessage response = await Http.SendAsync(request, timeout.Token);
            JObject data = JObject.Parse(await response.Content.ReadAsStringAsync());
            return new JObject() { ["models"] = new JArray((data["data"] as JArray ?? []).Select(m => $"{m["id"]}").Where(id => !id.EndsWith(".part")).Order()), ["default"] = settings.default_model };
        }
        catch (Exception ex)
        {
            return new JObject() { ["error"] = $"LLM server not reachable at {settings.url} ({ex.Message}). Start it with: cd ~/Project/h3-studio/deploy/llm && docker compose up -d" };
        }
    }
}
