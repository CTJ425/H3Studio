using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using SwarmUI.Accounts;
using SwarmUI.Utils;
using SwarmUI.WebAPI;

namespace H3Studio.Extensions;

/// <summary>MiniMax-H3 Ref2VA ("參考生成") for H3 Studio: replace a person in a video, transfer motion, multi-reference generation,
/// continue a video, and speak with a reference voice. Builds the full-reference prompts (subject_definitions / summary /
/// retention_analysis / detailed_description / soundscape) that local Ref2VA needs because the official H3-Context-IR layer is
/// API-only, prepares the source media with ffmpeg, and post-processes outputs (source sound back in, continuation joined).
/// Generation itself runs through <see cref="GenerateJobs"/> as engine "h3-ref2va", in the shared GPU queue.</summary>
public static class RefStudio
{
    public const string EngineID = "h3-ref2va";
    public const string Model = "minimax_h3_ref2va_pruned-Q4_K.gguf";

    public const string Acc8 = "MiniMax-H3-Ref2VA-Acc-8Step_comfy";
    public const string Pika4 = "pika_h3_flex_turbo_4step_ref2va_lite_r32";
    public const string CharSwap = "h3_ref_char_replace_v1.3";
    public const string CharSwapTrigger = "ero_swap";

    public record ModeInfo(string ID, string Label, bool NeedsVideo, bool TakesVideo, bool NeedsPicture, bool NeedsAudio, string Loras, int Steps);

    /// <summary>The modes and the model + LoRA combination each one uses by default (picked by the E2E bench, see docs).</summary>
    public static readonly Dictionary<string, ModeInfo> Modes = new()
    {
        ["swap"] = new("swap", "影片換角", NeedsVideo: true, TakesVideo: true, NeedsPicture: true, NeedsAudio: false, Acc8, 8),
        ["motion"] = new("motion", "動作遷移", NeedsVideo: true, TakesVideo: true, NeedsPicture: true, NeedsAudio: false, Acc8, 8),
        ["multi"] = new("multi", "多參考生成", NeedsVideo: false, TakesVideo: false, NeedsPicture: true, NeedsAudio: false, Acc8, 8),
        // Extend: Pika 4-step measured the same as Acc-8 (same person 0.55, seam 0.88, two seeds) in half the time.
        ["extend"] = new("extend", "影片延長", NeedsVideo: true, TakesVideo: true, NeedsPicture: false, NeedsAudio: false, Pika4, 4),
        ["voice"] = new("voice", "參考音色", NeedsVideo: false, TakesVideo: false, NeedsPicture: true, NeedsAudio: true, Acc8, 8),
    };

    public static JObject DefaultParams() => new()
    {
        ["model"] = Model,
        ["vae"] = "minimax_h3_video_vae_fp16",
        ["steps"] = 8,
        ["cfgscale"] = 1,
        ["sampler"] = "euler",
        ["scheduler"] = "simple",
        ["videofps"] = 24,
        ["width"] = 640,
        ["height"] = 352
    };

    /// <summary>The settings a mode runs with: the engine defaults, then the mode's LoRAs and steps.</summary>
    public static JObject ModeParams(string mode)
    {
        JObject p = DefaultParams();
        if (Modes.TryGetValue(mode, out ModeInfo m))
        {
            p["loras"] = m.Loras;
            p["loraweights"] = string.Join(",", m.Loras.Split(',').Select(_ => "1"));
            p["steps"] = m.Steps;
        }
        return p;
    }

    /// <summary>MiniMax-H3 clip lengths are 17k + 5 frames at 24 fps.</summary>
    public static int Frames(double seconds)
    {
        int n = Math.Max(5, (int)Math.Round(seconds * 24));
        while (n % 17 != 5)
        {
            n++;
        }
        return n;
    }

    // ---------------- prompt ----------------

    static string Line(string text) => Regex.Replace(text ?? "", @"\s+", " ").Trim().TrimEnd('.', '。').Trim();

    static string Join(IList<string> items) => items.Count switch { 0 => "", 1 => items[0], _ => string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1] };

    static string Pronoun(string description)
    {
        string d = description.ToLowerInvariant();
        if (Regex.IsMatch(d, @"\b(woman|girl|lady|female|she)\b"))
        {
            return "Her";
        }
        return Regex.IsMatch(d, @"\b(man|guy|male|boy|he)\b") ? "His" : "Their";
    }

    static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>The roles one reference picture can give the new character (swap mode), as in the character-swap LoRA's training prompts.</summary>
    public static readonly Dictionary<string, string[]> PictureRoles = new()
    {
        ["face+hair"] = ["face", "hair"],
        ["face"] = ["face"],
        ["hair"] = ["hair"],
        ["body"] = ["body"],
        ["outfit"] = ["outfit"],
        ["appearance"] = ["appearance"],
    };

    /// <summary>Swap prompt in the format the character-swap LoRA was trained on (port of H3CharacterSwapPrompt, one new character, optional people who stay).</summary>
    static bool HasLora(string loras, string part) => (loras ?? "").Split(',').Any(l => l.Contains(part, StringComparison.OrdinalIgnoreCase));

    /// <summary>Swap without the character-swap LoRA: MiniMax's own full-reference video-editing format.</summary>
    public static string EditSwapPrompt(string character, string who, bool hasAudio)
    {
        string desc = Line(character), target = Line(who).Length > 0 ? Line(who) : "the main person";
        return "subject_definitions:\n"
            + $"<Subject 1> is {desc}, exactly as the person in <Picture 1>.\n<Video 1> is the source video for the target video edit.\n\n"
            + "summary:\n[video editing + reference generation] The target video is an edited version of <Video 1>. "
            + $"{Cap(target)} in <Video 1> is replaced by <Subject 1>, who performs the same movements with the same timing, while the camera, framing, lighting and background of <Video 1> stay unchanged.\n\n"
            + "retention_analysis:\n<Subject 1> (appears in [Shot 1]): fully_preserved - the face and hairstyle of the person in <Picture 1> are kept.\n"
            + $"<Video 1> (source video editing): fully_preserved - camera, framing, lighting, setting, motion and timing are maintained; only {target} is replaced by <Subject 1>.\n\n"
            + "detailed_description:\nThe target video matches the style of <Video 1>.\n"
            + $"[Shot 1] The shot begins from the source <Video 1>. <Subject 1> does exactly what {target} does in <Video 1>, with the same poses, gestures, gaze, expressions and mouth movements. "
            + "<Subject 1> has exactly the face and hairstyle of the person in <Picture 1>.\n\n"
            + "overall_soundscape:\n" + (hasAudio ? "<Audio 1> is the entire soundtrack, preserving its voices and their timing; no additional sound is generated." : "As in <Video 1>.")
            + "\n\nnon_diegetic_music:\nNone.";
    }

    static string Cap(string s) => s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s;

    public static string SwapPrompt(string character, List<string> roles, string who, List<string> others, bool hasAudio, bool trigger)
    {
        string desc = Line(character);
        string subject = trigger ? $"{CharSwapTrigger} {desc}" : desc;
        string pron = Pronoun(desc);
        List<(string tag, string[] roles)> pics = roles.Select((r, i) => ($"<Picture {i + 1}>", PictureRoles.GetValueOrDefault(r, PictureRoles["face+hair"]))).ToList();
        List<string> having(string role) => pics.Where(p => p.roles.Contains(role)).Select(p => p.tag).ToList();
        List<string> faces = having("face"), hairs = having("hair"), outfits = having("outfit"), bodies = having("body"), looks = having("appearance");
        List<string> parts = [$"<Subject 1> is {subject}."];
        if (faces.Count > 0)
        {
            string line = $"{pron} face comes exactly from {faces[0]}";
            if (faces.Count > 1)
            {
                line += $", and {Join(faces.Skip(1).ToList())} {(faces.Count == 2 ? "shows the same face from another angle" : "show the same face from other angles")} as reinforcement";
            }
            parts.Add(line + ".");
        }
        if (hairs.Count > 0)
        {
            parts.Add($"{pron} hairstyle comes from {Join(hairs)}.");
        }
        if (outfits.Count > 0)
        {
            parts.Add($"{pron} outfit comes from {Join(outfits)}.");
        }
        if (bodies.Count > 0)
        {
            parts.Add($"{pron} body type and build come from {Join(bodies)}.");
        }
        if (looks.Count > 0)
        {
            parts.Add($"{pron} overall appearance comes from {Join(looks)}.");
        }
        List<string> sd = [string.Join(" ", parts)];
        List<string> sources = [];
        if (faces.Count > 0) sources.Add($"the face of {faces[0]}");
        if (hairs.Count > 0) sources.Add($"the hairstyle and hair color of {hairs[0]}");
        if (outfits.Count > 0) sources.Add($"the clothing of {outfits[0]}");
        if (bodies.Count > 0) sources.Add($"the body type and build of {bodies[0]}");
        if (looks.Count > 0) sources.Add($"the overall appearance of {looks[0]}");
        List<string> clauses = ["<Subject 1>" + (sources.Count > 0 ? " with " + Join(sources) : "")];
        int n = 2;
        foreach (string other in others.Select(Line).Where(o => o.Length > 0))
        {
            sd.Add($"<Subject {n}> is {other}.");
            clauses.Add($"<Subject {n}>");
            n++;
        }
        List<string> ra = [];
        foreach ((string tag, string[] r) in pics)
        {
            bool solo = r.Length == 1;
            List<string> labels = [], descs = [];
            string marker = null;
            foreach (string role in r)
            {
                switch (role)
                {
                    case "face":
                        labels.Add("face source for <Subject 1>");
                        descs.Add("the facial identity and features are retained exactly" + (!r.Contains("hair") && hairs.Count > 0 ? "; the hair in this picture is ignored and replaced" : ""));
                        marker ??= "partially_preserved";
                        break;
                    case "hair":
                        labels.Add("hair source for <Subject 1>");
                        descs.Add(solo ? "only the hairstyle and color are applied to <Subject 1>; the face in this picture is not used" : "the hairstyle and color are applied to <Subject 1>");
                        marker ??= "attribute_transfer";
                        break;
                    case "outfit":
                        labels.Add("outfit source for <Subject 1>");
                        descs.Add(solo ? "only the clothing is applied to <Subject 1>; the face and hair in this picture are not used" : "the clothing is applied to <Subject 1>");
                        marker ??= "attribute_transfer";
                        break;
                    case "body":
                        labels.Add("body source for <Subject 1>");
                        descs.Add(solo ? "only the body type, build, and proportions are applied to <Subject 1>; the face and hair in this picture are not used" : "the body type, build, and proportions are applied to <Subject 1>");
                        marker ??= "attribute_transfer";
                        break;
                    case "appearance":
                        labels.Add("appearance source for <Subject 1>");
                        descs.Add("the overall appearance is applied to <Subject 1>");
                        marker ??= "partially_preserved";
                        break;
                }
            }
            ra.Add($"{tag} ({string.Join(", ", labels)}): {marker} - {string.Join("; ", descs)}.");
        }
        string description = "Preserve <Video 1>'s scene, background, lighting, framing, camera movement, and action timing. Match its body poses, gestures, head movements, gaze, "
            + "facial expressions, fluids, and mouth movements throughout the shot. Apply only the character changes specified in subject_definitions.";
        if (Line(who).Length > 0)
        {
            description += $" Replace {Line(who)} with <Subject 1>.";
        }
        string prompt = "subject_definitions:\n" + string.Join("\n", sd) + "\n\n"
            + $"summary:\n[reference generation] Generate {Join(clauses)}.\n\n"
            + "retention_analysis:\n" + string.Join("\n", ra) + "\n\n"
            + "detailed_description: " + description;
        if (hasAudio)
        {
            prompt += "\n\noverall_soundscape: <Audio 1> is the entire soundtrack, preserving its voices and their timing; no additional sound is generated.";
        }
        return prompt;
    }

    static string Section(string name, params string[] lines) => $"{name}:\n{string.Join("\n", lines.Where(l => !string.IsNullOrWhiteSpace(l)))}";

    const string StyleLine = "The target video is in realistic photographic style.";

    /// <summary>Motion transfer: the person in the picture moves like the person in the video, in the picture's or the described setting.</summary>
    public static string MotionPrompt(string character, bool scenePicture, string scene, string action, string sound)
    {
        string desc = Line(character);
        string pron = Pronoun(desc);
        string setting = scenePicture ? " in <Subject 2>" : Line(scene).Length > 0 ? $" in {Line(scene)}" : "";
        return string.Join("\n\n",
            Section("subject_definitions",
                $"<Subject 1> is {desc}. {pron} face, hairstyle and outfit come from <Picture 1>.",
                scenePicture ? "<Subject 2> is the setting shown in <Picture 2>." : "",
                "<Video 1> is the motion and camera reference: the body movement, poses, timing and camera movement of the person in it are followed."),
            Section("summary", $"[reference generation] Generate <Subject 1>{setting} performing the movements of the person in <Video 1>, with the same timing and camera movement."),
            Section("retention_analysis",
                $"<Subject 1> (appears in [Shot 1]): fully_preserved - the face, hairstyle and outfit of <Picture 1> are kept.",
                scenePicture ? "<Subject 2> (appears in [Shot 1]): fully_preserved - the setting, lighting and layout of <Picture 2> are kept." : "",
                "<Video 1> (motion and camera structure): partially_preserved - only the body poses, gestures, movement timing and camera movement are transferred; the person, clothing and background of <Video 1> are not used."),
            Section("detailed_description", StyleLine,
                $"[Shot 1] <Subject 1>{setting}{(Line(action).Length > 0 ? $": {Line(action)}" : "")}. <Subject 1> performs exactly the same poses, gestures, steps and head turns as the person in <Video 1>, at the same moments, and the camera moves as in <Video 1>. {pron} face, hair and outfit stay exactly as in <Picture 1>."),
            Section("overall_soundscape", Line(sound).Length > 0 ? Line(sound) + "." : "Natural ambient sound that fits the setting."),
            Section("non_diegetic_music", "None."));
    }

    /// <summary>Multi-reference generation: up to 9 pictures, each a character, a setting, an object or a style.</summary>
    public static string MultiPrompt(List<(string role, string text)> pictures, string scene, string action, string sound)
    {
        List<string> sd = [], ra = [], subjects = [];
        int subject = 1;
        string styleNote = "";
        for (int i = 0; i < pictures.Count; i++)
        {
            string tag = $"<Picture {i + 1}>";
            string text = Line(pictures[i].text);
            switch (pictures[i].role)
            {
                case "style":
                    sd.Add($"{tag} is the style reference: its color palette, lighting and rendering style are followed.");
                    ra.Add($"{tag} (style reference): weak_reference - only the color palette, lighting and rendering style are followed.");
                    styleNote = $" Its look follows the style of {tag}.";
                    break;
                case "scene":
                    sd.Add($"<Subject {subject}> is the setting shown in {tag}{(text.Length > 0 ? $", {text}" : "")}.");
                    ra.Add($"<Subject {subject}> (appears in [Shot 1]): fully_preserved - the setting, layout and lighting of {tag} are kept.");
                    subjects.Add($"<Subject {subject}>");
                    subject++;
                    break;
                case "object":
                    sd.Add($"<Subject {subject}> is {(text.Length > 0 ? text : "the object")} shown in {tag}.");
                    ra.Add($"<Subject {subject}> (appears in [Shot 1]): fully_preserved - the shape, colors and details of the object in {tag} are kept.");
                    subjects.Add($"<Subject {subject}>");
                    subject++;
                    break;
                default:
                    string who = text.Length > 0 ? text : "the person";
                    sd.Add($"<Subject {subject}> is {who}. {Pronoun(who)} face, hairstyle and outfit come from {tag}.");
                    ra.Add($"<Subject {subject}> (appears in [Shot 1]): fully_preserved - the face, hairstyle and outfit of {tag} are kept.");
                    subjects.Add($"<Subject {subject}>");
                    subject++;
                    break;
            }
        }
        string what = Line(action).Length > 0 ? Line(action) : $"{Join(subjects)} appear together";
        return string.Join("\n\n",
            Section("subject_definitions", sd.ToArray()),
            Section("summary", $"[reference generation] {Capital(what)}{(Line(scene).Length > 0 ? $", {Line(scene)}" : "")}."),
            Section("retention_analysis", ra.ToArray()),
            Section("detailed_description", StyleLine + styleNote, $"[Shot 1] {Capital(what)}{(Line(scene).Length > 0 ? $". {Capital(Line(scene))}" : "")}. Every subject keeps exactly the look of its reference picture."),
            Section("overall_soundscape", Line(sound).Length > 0 ? Line(sound) + "." : "Natural ambient sound that fits the scene."),
            Section("non_diegetic_music", "None."));
    }

    /// <summary>Video continuation: the clip continues from the last frame of the source.</summary>
    public static string ExtendPrompt(string action, string scene, string sound)
    {
        string what = Line(action).Length > 0 ? Line(action) : "the action continues naturally";
        return string.Join("\n\n",
            Section("subject_definitions", "<Video 1> is the source video; the target video continues directly from its last frame."),
            Section("summary", $"[video continuation] The target video continues <Video 1> from its final moment: {what}."),
            Section("retention_analysis", "<Video 1> (continuation starting point): fully_preserved - the people, their faces and outfits, the setting, lighting, camera style and sound of <Video 1> continue seamlessly."),
            Section("detailed_description", "The target video matches the look of <Video 1>.",
                $"[Shot 1] Continuing seamlessly from the last frame of <Video 1>{(Line(scene).Length > 0 ? $", {Line(scene)}" : "")}, {what}. The people keep exactly their faces, hair and clothes from <Video 1>."),
            Section("overall_soundscape", Line(sound).Length > 0 ? Line(sound) + "." : "The ambience of <Video 1> continues."),
            Section("non_diegetic_music", "None."));
    }

    /// <summary>Reference voice: the person in the picture says the line with the voice of the reference audio.</summary>
    public static string VoicePrompt(string character, string dialogue, string scene, string action)
    {
        string desc = Line(character);
        string pron = Pronoun(desc);
        string line = Regex.Replace(dialogue ?? "", @"\s+", " ").Trim();
        string language = Regex.IsMatch(line, @"\p{IsCJKUnifiedIdeographs}") ? "Chinese" : "English";
        string where = Line(scene).Length > 0 ? Line(scene) : "a medium close-up, facing the camera";
        return string.Join("\n\n",
            Section("subject_definitions",
                $"<Subject 1> is {desc}. {pron} face, hairstyle and outfit come from <Picture 1>.",
                "<Audio 1> is the voice-timbre reference for <Subject 1> (S1)."),
            Section("summary", $"[reference generation + audio reference] Generate <Subject 1> speaking to the camera with the voice of <Audio 1>."),
            Section("retention_analysis",
                "<Subject 1> (appears in [Shot 1]): fully_preserved - the face, hairstyle and outfit of <Picture 1> are kept.",
                "<Audio 1>: reference - <Subject 1> (S1) speaks with the voice timbre and delivery of <Audio 1> without copying the original signal."),
            Section("detailed_description", StyleLine,
                $"[Shot 1] {Capital(where)}. <Subject 1>{(Line(action).Length > 0 ? $" {Line(action)}" : "")}. <Subject 1> (S1) says, <d>[{language}] {line}</d> {pron} lips move in sync with every word."),
            Section("overall_soundscape", "The clear voice of <Subject 1> over a quiet room tone."),
            Section("non_diegetic_music", "None."));
    }

    /// <summary>Text fields a user may write in Chinese; translated to English for the prompt (dialogue keeps its language).</summary>
    static readonly string[] TranslatableFields = ["character", "who", "scene", "action", "sound", "others"];

    static async Task<JObject> ToEnglish(JObject spec, CancellationToken cancel)
    {
        JObject fields = new();
        foreach (string key in TranslatableFields)
        {
            if (spec[key] is JToken t && Regex.IsMatch($"{t}", @"\p{IsCJKUnifiedIdeographs}"))
            {
                fields[key] = $"{t}";
            }
        }
        JArray pictures = spec["pictures"] as JArray ?? [];
        for (int i = 0; i < pictures.Count; i++)
        {
            if (Regex.IsMatch($"{pictures[i]?["text"]}", @"\p{IsCJKUnifiedIdeographs}"))
            {
                fields[$"picture_{i}"] = $"{pictures[i]["text"]}";
            }
        }
        if (!fields.HasValues)
        {
            return spec;
        }
        JObject schema = new() { ["type"] = "object", ["properties"] = new JObject(fields.Properties().Select(p => new JProperty(p.Name, new JObject() { ["type"] = "string" }))), ["required"] = new JArray(fields.Properties().Select(p => p.Name)) };
        string user = "Translate each field into natural English for an AI video prompt. Keep names. Describe people plainly (e.g. 'a woman in her 20s with long black hair').\n" + fields.ToString();
        (JObject result, _, _) = await StoryboardPlanner.Chat(null, user, schema, 1200, cancel, 0.2, StoryboardPlanner.TranslatorPrompt);
        JObject english = (JObject)spec.DeepClone();
        foreach (JProperty p in result.Properties())
        {
            if (p.Name.StartsWith("picture_") && int.TryParse(p.Name[8..], out int i) && english["pictures"] is JArray arr && i < arr.Count)
            {
                arr[i]["text"] = $"{p.Value}";
            }
            else
            {
                english[p.Name] = $"{p.Value}";
            }
        }
        return english;
    }

    /// <summary>The prompt for a ref spec {mode, character, who, others, scene, action, sound, dialogue, pictures:[{role, text}], has_video, has_audio, scene_picture}.</summary>
    public static async Task<string> BuildPrompt(JObject spec, string loras, CancellationToken cancel)
    {
        spec = await ToEnglish(spec, cancel);
        string mode = $"{spec["mode"]}";
        List<JToken> pictures = (spec["pictures"] as JArray)?.ToList() ?? [];
        string S(string key) => $"{spec[key]}";
        bool trigger = (loras ?? "").Split(',').Any(l => l.Trim().StartsWith("h3_ref_char_replace"));
        switch (mode)
        {
            case "swap" when HasLora(loras, "FaceSwap"):
                // SS FaceSwap LoRA: trigger word + a short replace instruction (the format it was trained on).
                return $"Faceswap. Replace only {(S("who").Length > 0 ? Line(S("who")) : "the main person")} in <Video 1> with the character in <Picture 1>. "
                    + $"Keep the replacement character's identity from <Picture 1>{(S("character").Length > 0 ? $": {Line(S("character"))}" : "")}. "
                    + "Preserve the source video's camera, background, lighting, motion and timing." + (spec["has_audio"]?.Value<bool>() == true ? " <Audio 1> is the entire soundtrack." : "");
            case "swap" when !trigger:
                return EditSwapPrompt(S("character").Length > 0 ? S("character") : "a person", S("who"), spec["has_audio"]?.Value<bool>() ?? false);
            case "swap":
                List<string> others = S("others").Split('\n', ',', '，', '、').Select(Line).Where(o => o.Length > 0).ToList();
                return SwapPrompt(S("character").Length > 0 ? S("character") : "a person", pictures.Select(p => $"{p["role"]}").ToList(), S("who"), others, spec["has_audio"]?.Value<bool>() ?? false, trigger);
            case "motion":
                return MotionPrompt(S("character").Length > 0 ? S("character") : "the person", pictures.Count > 1 && $"{pictures[1]["role"]}" == "scene", S("scene"), S("action"), S("sound"));
            case "multi":
                return MultiPrompt(pictures.Select(p => ($"{p["role"]}", $"{p["text"]}")).ToList(), S("scene"), S("action"), S("sound"));
            case "extend":
                return ExtendPrompt(S("action"), S("scene"), S("sound"));
            case "voice":
                return VoicePrompt(S("character").Length > 0 ? S("character") : "the person", S("dialogue"), S("scene"), S("action"));
        }
        throw new ArgumentException($"Unknown mode '{mode}'.");
    }

    // ---------------- media ----------------

    public static string RefDir(Session session) => Path.Combine(Path.GetFullPath(Utilities.CombinePathWithAbsolute(Environment.CurrentDirectory, session.User.OutputDirectory)), "h3studio", "ref");

    static async Task<string> SourceFile(Session session, string source, string temp)
    {
        if (source.StartsWith("data:"))
        {
            int comma = source.IndexOf(',');
            if (comma < 0)
            {
                return null;
            }
            await File.WriteAllBytesAsync(temp, Convert.FromBase64String(source[(comma + 1)..]));
            return temp;
        }
        string userRoot = Path.GetFullPath(Utilities.CombinePathWithAbsolute(Environment.CurrentDirectory, session.User.OutputDirectory));
        return H3StudioExtension.ResolveOwnOutput(session, source, userRoot);
    }

    static async Task<(int code, string log)> Ffmpeg(params string[] args)
    {
        int exitCode = -1;
        string log = await Utilities.QuickRunProcess(Utilities.FfmegLocation.Value, ["-y", "-hide_banner", "-loglevel", "error", .. args], setExitCode: c => exitCode = c);
        return (exitCode, log);
    }

    public static async Task<double> Duration(string file)
    {
        string probe = Utilities.FfmegLocation.Value.Replace("ffmpeg", "ffprobe");
        int exitCode = -1;
        string text = await Utilities.QuickRunProcess(File.Exists(probe) ? probe : "ffprobe", ["-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", file], setExitCode: c => exitCode = c);
        return double.TryParse(text.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : 0;
    }

    static async Task<bool> HasAudio(string file)
    {
        string probe = Utilities.FfmegLocation.Value.Replace("ffmpeg", "ffprobe");
        string text = await Utilities.QuickRunProcess(File.Exists(probe) ? probe : "ffprobe", ["-v", "error", "-select_streams", "a", "-show_entries", "stream=codec_type", "-of", "csv=p=0", file]);
        return text.Contains("audio");
    }

    /// <summary>A prepared source video: a 24 fps clip cropped to the generation size (what the model sees), its sound as wav, and the full upload (for joining).</summary>
    public record Source(string ClipPath, string WavPath, string FullPath, double Seconds, string ClipDataUrl, string WavDataUrl);

    /// <summary>Cuts the part of the upload the model needs: from `start` for `seconds` (swap, motion), or the last `seconds` (extend), at 24 fps and the generation size.</summary>
    public static async Task<(Source source, string error)> PrepareVideo(Session session, string upload, string jobId, double seconds, double start, bool tail, int width, int height)
    {
        string dir = RefDir(session);
        Directory.CreateDirectory(dir);
        string full = await SourceFile(session, upload, Path.Combine(dir, $"{jobId}_upload.bin"));
        if (full is null)
        {
            return (null, "video must be a video data URL or one of your own generated mp4 files.");
        }
        string normalized = Path.Combine(dir, $"{jobId}_source_full.mp4");
        (int code, string log) = await Ffmpeg("-i", full, "-vf", $"fps=24,scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height}", "-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-pix_fmt", "yuv420p", "-c:a", "aac", "-ac", "2", "-ar", "48000", normalized);
        if (full.EndsWith("_upload.bin"))
        {
            File.Delete(full);
        }
        if (code != 0)
        {
            return (null, $"ffmpeg could not read the video: {log}");
        }
        double total = await Duration(normalized);
        if (total < 0.3)
        {
            return (null, "The video is too short (needs at least 0.3 s).");
        }
        // Up to the 17k+5 frame grid (3 s -> 73 frames = 3.04 s), so the clip is never a frame short of what the job asks for.
        double take = Math.Min(Frames(seconds) / 24.0 + 0.02, Math.Min(15, total - (tail ? 0 : start)));
        double from = tail ? Math.Max(0, total - take) : Math.Clamp(start, 0, Math.Max(0, total - 0.3));
        string clip = Path.Combine(dir, $"{jobId}_source.mp4");
        (code, log) = await Ffmpeg("-ss", from.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), "-i", normalized, "-t", take.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), "-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-pix_fmt", "yuv420p", "-c:a", "aac", "-ac", "2", "-ar", "48000", clip);
        if (code != 0)
        {
            return (null, $"ffmpeg could not cut the video: {log}");
        }
        string wav = null, wavData = null;
        if (await HasAudio(clip))
        {
            wav = Path.Combine(dir, $"{jobId}_source.wav");
            (code, _) = await Ffmpeg("-i", clip, "-vn", "-ac", "2", "-ar", "48000", wav);
            if (code == 0)
            {
                wavData = $"data:audio/wav;base64,{Convert.ToBase64String(await File.ReadAllBytesAsync(wav))}";
            }
            else
            {
                wav = null;
            }
        }
        double clipSeconds = await Duration(clip);
        return (new Source(clip, wav, normalized, clipSeconds, $"data:video/mp4;base64,{Convert.ToBase64String(await File.ReadAllBytesAsync(clip))}", wavData), null);
    }

    /// <summary>A reference voice clip: up to 15 s, stereo 48 kHz wav.</summary>
    public static async Task<(string dataUrl, string error)> PrepareAudio(Session session, string upload, string jobId)
    {
        string dir = RefDir(session);
        Directory.CreateDirectory(dir);
        string input = await SourceFile(session, upload, Path.Combine(dir, $"{jobId}_voice.bin"));
        if (input is null)
        {
            return (null, "audio must be an audio data URL.");
        }
        string wav = Path.Combine(dir, $"{jobId}_voice.wav");
        (int code, string log) = await Ffmpeg("-i", input, "-vn", "-t", "15", "-ac", "2", "-ar", "48000", wav);
        if (input.EndsWith("_voice.bin"))
        {
            File.Delete(input);
        }
        if (code != 0)
        {
            return (null, $"ffmpeg could not read the audio: {log}");
        }
        if (await Duration(wav) < 2)
        {
            return (null, "The voice clip must be at least 2 seconds long.");
        }
        return ($"data:audio/wav;base64,{Convert.ToBase64String(await File.ReadAllBytesAsync(wav))}", null);
    }

    /// <summary>Puts the source sound back on a generated clip (the model's own sound is a re-synthesis). Returns the new View URL, or the original on failure.</summary>
    public static async Task<string> WithSourceSound(Session session, string viewUrl, string wav, string userRoot)
    {
        string video = H3StudioExtension.ResolveOwnOutput(session, viewUrl, userRoot);
        if (video is null || wav is null || !File.Exists(wav))
        {
            return viewUrl;
        }
        string output = Path.Combine(Path.GetDirectoryName(video), Path.GetFileNameWithoutExtension(video) + "-原音.mp4");
        (int code, string log) = await Ffmpeg("-i", video, "-i", wav, "-map", "0:v", "-map", "1:a", "-c:v", "copy", "-c:a", "aac", "-shortest", output);
        if (code != 0)
        {
            Logs.Warning($"[H3 Ref] could not put the source sound back: {log}");
            return viewUrl;
        }
        return viewUrl[..(viewUrl.LastIndexOf('/') + 1)] + Uri.EscapeDataString(Path.GetFileName(output));
    }

    /// <summary>Source video + continuation as one file (re-encoded; both are already at the generation size and 24 fps). Returns the View URL or null.</summary>
    public static async Task<string> JoinContinuation(Session session, string fullSource, string viewUrl, string userRoot, string jobId, int width, int height)
    {
        string clip = H3StudioExtension.ResolveOwnOutput(session, viewUrl, userRoot);
        if (clip is null || !File.Exists(fullSource))
        {
            return null;
        }
        string name = $"extend_{jobId}.mp4";
        string output = Path.Combine(RefDir(session), name);
        bool sourceSound = await HasAudio(fullSource), clipSound = await HasAudio(clip);
        List<string> args = ["-i", fullSource, "-i", clip, "-f", "lavfi", "-t", "60", "-i", "anullsrc=r=48000:cl=stereo"];
        string a0 = sourceSound ? "[0:a]" : "[2:a]", a1 = clipSound ? "[1:a]" : "[2:a]";
        string scale = $"scale={width}:{height}:force_original_aspect_ratio=increase,crop={width}:{height},setsar=1,fps=24,format=yuv420p";
        // Each part's sound is padded (silence) and cut to its own video length, so the two halves stay in sync.
        string Len(double d) => d.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        string filter = $"[0:v]{scale}[v0];[1:v]{scale}[v1];"
            + $"{a0}aresample=48000,aformat=channel_layouts=stereo,apad,atrim=0:{Len(await Duration(fullSource))}[a0];"
            + $"{a1}aresample=48000,aformat=channel_layouts=stereo,apad,atrim=0:{Len(await Duration(clip))}[a1];"
            + "[v0][a0][v1][a1]concat=n=2:v=1:a=1[v][a]";
        args.AddRange(["-filter_complex", filter, "-map", "[v]", "-map", "[a]", "-c:v", "libx264", "-preset", "veryfast", "-crf", "18", "-c:a", "aac", output]);
        (int code, string log) = await Ffmpeg(args.ToArray());
        if (code != 0)
        {
            Logs.Warning($"[H3 Ref] could not join the continuation: {log}");
            return null;
        }
        return $"View/{session.User.UserID}/h3studio/ref/{Uri.EscapeDataString(name)}";
    }

    // ---------------- Gemma: describe the source (stands in for H3-Context-IR) ----------------

    static readonly JObject DescribeSchema = JObject.Parse("""
        {"type":"object","properties":{
          "people":{"type":"array","items":{"type":"object","properties":{"where":{"type":"string"},"looks":{"type":"string"}},"required":["where","looks"]}},
          "scene":{"type":"string"},"action":{"type":"string"},"camera":{"type":"string"},"sound":{"type":"string"},
          "people_zh":{"type":"string","description":"繁體中文（台灣用字）"},"scene_zh":{"type":"string","description":"繁體中文（台灣用字）"},"action_zh":{"type":"string","description":"繁體中文（台灣用字）"}},
         "required":["people","scene","action","camera","sound","people_zh","scene_zh","action_zh"]}
        """);

    /// <summary>Asks the local vision LLM to describe three frames of a video (or one picture): who is where, the setting, the action, the camera.</summary>
    public static async Task<JObject> Describe(Session session, string upload, CancellationToken cancel)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"h3ref_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            List<string> frames = [];
            if (upload.StartsWith("data:image/"))
            {
                string img = await KeyframeGenerator.PrepareImage(session, upload, 768, 0);
                if (img is not null)
                {
                    frames.Add(img);
                }
            }
            else
            {
                string file = await SourceFile(session, upload, Path.Combine(dir, "in.bin"));
                if (file is null)
                {
                    throw new ArgumentException("Not a video or picture.");
                }
                double total = await Duration(file);
                foreach (double at in new[] { 0.1, 0.5, 0.9 })
                {
                    string png = Path.Combine(dir, $"f{at}.jpg");
                    (int code, _) = await Ffmpeg("-ss", (total * at).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), "-i", file, "-frames:v", "1", "-vf", "scale=640:-2", png);
                    if (code == 0 && File.Exists(png))
                    {
                        frames.Add($"data:image/jpeg;base64,{Convert.ToBase64String(await File.ReadAllBytesAsync(png))}");
                    }
                }
            }
            if (frames.Count == 0)
            {
                throw new InvalidOperationException("Could not read any frame.");
            }
            string text = (frames.Count > 1 ? "These are three frames (start, middle, end) of one short video. " : "This is one picture. ")
                + "Describe it for an AI video prompt, in plain factual English: people (where each one is in the frame, e.g. 'the man on the left', and how they look: age, hair, clothes), "
                + "the scene (place, lighting), the action over time, the camera (framing and movement), and the likely sound. Then give people, scene and action again in Traditional Chinese as written in Taiwan (people_zh, scene_zh, action_zh): 繁體字，例如「頭髮」「鬍子」「這個」，never Simplified characters like 头发、胡子、这个.";
            JArray content = [new JObject() { ["type"] = "text", ["text"] = text }];
            foreach (string f in frames)
            {
                content.Add(new JObject() { ["type"] = "image_url", ["image_url"] = new JObject() { ["url"] = f } });
            }
            (JObject result, _, _) = await StoryboardPlanner.ChatContent(content, DescribeSchema, 1500, cancel);
            return result;
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // ---------------- API ----------------

    [API.APIDescription("Ref2VA (參考生成): the modes, their default settings, and the prompt for a spec, for the H3 Studio page to show and let the user edit.", "\"prompt\": \"...\", \"params\": {...}")]
    public static async Task<JObject> H3StudioRefPrompt(Session session,
        [API.APIParameter("Body: spec {mode: swap|motion|multi|extend|voice, character, who, others, scene, action, sound, dialogue, pictures:[{role, text}], has_audio}, loras (optional, the LoRAs that will run; decides the swap trigger word). Without spec: only the modes.")] JObject raw)
    {
        JObject modes = new(Modes.Values.Select(m => new JProperty(m.ID, new JObject() { ["label"] = m.Label, ["needs_video"] = m.NeedsVideo, ["needs_picture"] = m.NeedsPicture, ["needs_audio"] = m.NeedsAudio, ["params"] = ModeParams(m.ID) })));
        if (raw["spec"] is not JObject spec)
        {
            return new JObject() { ["modes"] = modes };
        }
        string mode = $"{spec["mode"]}";
        if (!Modes.ContainsKey(mode))
        {
            return new JObject() { ["error"] = $"Unknown mode '{mode}'." };
        }
        string loras = $"{raw["loras"]}".Trim();
        if (loras.Length == 0)
        {
            loras = Modes[mode].Loras;
        }
        try
        {
            using CancellationTokenSource cancel = Utilities.TimedCancel(TimeSpan.FromMinutes(3));
            return new JObject() { ["prompt"] = await BuildPrompt(spec, loras, cancel.Token), ["params"] = ModeParams(mode), ["modes"] = modes };
        }
        catch (Exception ex)
        {
            return new JObject() { ["error"] = ex.Message };
        }
    }

    [API.APIDescription("Ref2VA helper: Gemma looks at a video (three frames) or a picture and describes the people, scene, action and camera, in English and Chinese.", "\"description\": {...}")]
    public static async Task<JObject> H3StudioRefDescribe(Session session,
        [API.APIParameter("Body: media (a video or image data URL, or one of your own generated mp4 View URLs).")] JObject raw)
    {
        string media = $"{raw["media"]}".Trim();
        if (media.Length == 0)
        {
            return new JObject() { ["error"] = "media is required." };
        }
        try
        {
            using CancellationTokenSource cancel = Utilities.TimedCancel(TimeSpan.FromMinutes(4));
            return new JObject() { ["description"] = await Describe(session, media, cancel.Token) };
        }
        catch (Exception ex)
        {
            return new JObject() { ["error"] = ex.Message };
        }
    }
}
