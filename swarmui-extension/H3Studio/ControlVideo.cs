using Newtonsoft.Json.Linq;
using SwarmUI.Builtin_ComfyUIBackend;
using SwarmUI.Media;
using SwarmUI.Text2Image;
using SwarmUI.Utils;

namespace H3Studio;

/// <summary>MiniMax-H3 Fun ControlNet Union (2.0 int8): a video whose edges (canny) or body poses (pose) steer a T2V/I2V generation.
/// Adds hidden params and one workflow step after the LoRAs: control video -> 24 fps -> preprocessor -> frame size -> MiniMaxH3FunControlNetApply.
/// Measured on the B580 at 640x352, 3 s: canny about 70 s, pose about 85 s. Depth was tried and barely steered anything, so it is left out.</summary>
public static class ControlVideo
{
    /// <summary>v2.0 int8 (4.5 GB): twice the control blocks of v1. Measured canny motion offset 0.008 vs v1's 0.016 for 70 s vs 66 s, same free VRAM (~4 GB).</summary>
    public const string PatchName = "minimax_h3_fun_controlnet_union_2.0_pruned_int8_convrot.safetensors";

    public static T2IRegisteredParam<string> Video, Kind, Box;
    public static T2IRegisteredParam<double> Strength;

    public static void Register()
    {
        Video = T2IParamTypes.Register<string>(new("H3 Control Video", "A video (data URL) whose edges or poses steer a MiniMax-H3 video. Set by H3 Studio.",
            "", Toggleable: true, VisibleNormally: false, IsAdvanced: true, OrderPriority: 50, ChangeWeight: 2));
        Kind = T2IParamTypes.Register<string>(new("H3 Control Type", "canny: keep shapes, composition and motion. pose: keep only the body motion (background and look follow the prompt).\n"
            + "inpaint: regenerate only inside the box (H3 Control Box), the rest of the video stays. inpaint_canny: the same, but the box keeps the source's motion and outline.",
            "canny", GetValues: _ => ["canny", "pose", "inpaint", "inpaint_canny"], VisibleNormally: false, IsAdvanced: true, OrderPriority: 51));
        Box = T2IParamTypes.Register<string>(new("H3 Control Box", "Inpaint area as x,y,width,height fractions of the frame (0..1), e.g. 0.3,0,0.4,1.",
            "", Toggleable: true, VisibleNormally: false, IsAdvanced: true, OrderPriority: 53));
        Strength = T2IParamTypes.Register<double>(new("H3 Control Strength", "How strongly the control video steers the result.",
            "1", Min: 0, Max: 2, Step: 0.05, VisibleNormally: false, IsAdvanced: true, OrderPriority: 52));
        // After the LoRAs (-10) so the control patch wraps the finished model.
        WorkflowGenerator.AddModelGenStep(Apply, -7);
    }

    static void Apply(WorkflowGenerator g)
    {
        if (g.LoadingModelType != "Base" || !g.IsMiniMaxH3() || !g.UserInput.TryGet(Video, out string data) || string.IsNullOrWhiteSpace(data))
        {
            return;
        }
        if (g.LoadingVAE is null)
        {
            Logs.Warning("[H3 Studio] Control video given but no VAE is loaded yet; skipping the ControlNet.");
            return;
        }
        WGNodeData video = g.LoadVideo(VideoFile.FromDataString(data), "${h3controlvideo}", false);
        int fps = g.Text2VideoFPS();
        int width = g.UserInput.GetImageWidth(), height = g.UserInput.GetImageHeight();
        int frames = g.UserInput.Get(T2IParamTypes.Text2VideoFrames, 73);
        string resampledAll = g.CreateNode("SwarmVideoResampleFPS", new JObject()
        {
            ["images"] = video.Path,
            ["fps_in"] = video.FPS,
            ["fps_out"] = fps,
            ["method"] = "linear"
        });
        // Exactly one control/source frame per generated frame.
        string resampled = g.CreateNode("ImageFromBatch", new JObject() { ["image"] = new JArray(resampledAll, 0), ["batch_index"] = 0, ["length"] = frames });
        string kind = g.UserInput.Get(Kind, "canny");
        bool inpaint = kind.StartsWith("inpaint");
        string control = kind == "pose"
            ? g.CreateNode("DWPreprocessor", new JObject()
            {
                ["image"] = new JArray(resampled, 0),
                ["detect_hand"] = "enable",
                ["detect_body"] = "enable",
                ["detect_face"] = "enable",
                ["resolution"] = 512,
                ["bbox_detector"] = "yolox_l.onnx",
                ["pose_estimator"] = "dw-ll_ucoco_384_bs5.torchscript.pt"
            })
            : g.CreateNode("Canny", new JObject()
            {
                ["image"] = new JArray(resampled, 0),
                ["low_threshold"] = 0.2,
                ["high_threshold"] = 0.5
            });
        string scaled = g.CreateNode("ImageScale", new JObject()
        {
            ["image"] = new JArray(control, 0),
            ["upscale_method"] = "bilinear",
            ["width"] = width,
            ["height"] = height,
            ["crop"] = "center"
        });
        string patch = g.CreateNode("ModelPatchLoader", new JObject() { ["name"] = PatchName });
        JObject inputs = new()
        {
            ["model"] = g.LoadingModel,
            ["model_patch"] = new JArray(patch, 0),
            ["vae"] = g.LoadingVAE,
            ["strength"] = g.UserInput.Get(Strength, 1),
            ["start_percent"] = 0.0,
            ["end_percent"] = 1.0
        };
        if (kind != "inpaint")
        {
            inputs["control_video"] = new JArray(scaled, 0);
        }
        if (inpaint)
        {
            // The box as a mask (1 = regenerate) with soft edges, repeated for every frame; the source frames fill everything else.
            double[] b = ParseBox(g.UserInput.Get(Box, ""));
            int bx = (int)(b[0] * width), by = (int)(b[1] * height), bw = Math.Max(8, (int)(b[2] * width)), bh = Math.Max(8, (int)(b[3] * height));
            string empty = g.CreateNode("SolidMask", new JObject() { ["value"] = 0.0, ["width"] = width, ["height"] = height });
            string filled = g.CreateNode("SolidMask", new JObject() { ["value"] = 1.0, ["width"] = bw, ["height"] = bh });
            string boxed = g.CreateNode("MaskComposite", new JObject() { ["destination"] = new JArray(empty, 0), ["source"] = new JArray(filled, 0), ["x"] = bx, ["y"] = by, ["operation"] = "add" });
            string grown = g.CreateNode("GrowMask", new JObject() { ["mask"] = new JArray(boxed, 0), ["expand"] = 8, ["tapered_corners"] = true });
            string asImage = g.CreateNode("MaskToImage", new JObject() { ["mask"] = new JArray(grown, 0) });
            string repeated = g.CreateNode("RepeatImageBatch", new JObject() { ["image"] = new JArray(asImage, 0), ["amount"] = frames });
            string mask = g.CreateNode("ImageToMask", new JObject() { ["image"] = new JArray(repeated, 0), ["channel"] = "red" });
            string source = g.CreateNode("ImageScale", new JObject()
            {
                ["image"] = new JArray(resampled, 0),
                ["upscale_method"] = "bilinear",
                ["width"] = width,
                ["height"] = height,
                ["crop"] = "center"
            });
            inputs["mask"] = new JArray(mask, 0);
            inputs["source_video"] = new JArray(source, 0);
        }
        string applied = g.CreateNode("MiniMaxH3FunControlNetApply", inputs);
        g.LoadingModel = [applied, 0];
    }

    /// <summary>"x,y,w,h" fractions -> clamped values; anything unreadable means the middle 40% of the width, full height.</summary>
    public static double[] ParseBox(string text)
    {
        double[] v = (text ?? "").Split(',').Select(p => double.TryParse(p.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : double.NaN).ToArray();
        if (v.Length != 4 || v.Any(double.IsNaN) || v[2] <= 0.01 || v[3] <= 0.01)
        {
            return [0.3, 0, 0.4, 1];
        }
        double x = Math.Clamp(v[0], 0, 0.99), y = Math.Clamp(v[1], 0, 0.99);
        return [x, y, Math.Clamp(v[2], 0.01, 1 - x), Math.Clamp(v[3], 0.01, 1 - y)];
    }
}
