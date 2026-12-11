using System.Collections.Concurrent;
using System.Text;
using Newtonsoft.Json.Linq;
using SwarmUI.Builtin_ComfyUIBackend;
using SwarmUI.Core;
using SwarmUI.Text2Image;
using SwarmUI.Utils;

namespace H3Studio.Extensions;

/// <summary>What ComfyUI is doing right now, for the monitor: the node it is executing (from the websocket messages Swarm forwards to
/// <see cref="T2IParamInput.ReceiveRawBackendData"/>), mapped to a phase the user understands, plus sampler steps.
/// ComfyUI runs one prompt at a time, so one global state is enough. Also covers our own ComfyUI restart on a model-family switch.</summary>
public static class ComfyPhase
{
    public record State(string Phase, string Label, string NodeClass, int Step, int Steps, DateTimeOffset Since);

    static volatile State current;

    /// <summary>Node id to class_type, per prompt id (read once from ComfyUI's /queue when the prompt starts).</summary>
    static readonly ConcurrentDictionary<string, Dictionary<string, string>> Graphs = new();

    static string runningPrompt, runningNode;

    public static State Current
    {
        get
        {
            State s = current;
            // A phase nobody updated for 30 minutes is stale (e.g. the socket died without a final message).
            return s is null || DateTimeOffset.Now - s.Since > TimeSpan.FromMinutes(30) ? null : s;
        }
    }

    public static void Set(string phase, string label, string nodeClass = null, int step = 0, int steps = 0)
    {
        State before = current;
        // Keep the start time while only the step count moves, so the monitor shows how long this phase has run.
        DateTimeOffset since = before is not null && before.Phase == phase && before.NodeClass == nodeClass ? before.Since : DateTimeOffset.Now;
        current = new State(phase, label, nodeClass, step, steps, since);
    }

    public static void Clear()
    {
        current = null;
    }

    public static JObject ToJson()
    {
        State s = Current;
        if (s is null)
        {
            return null;
        }
        return new JObject()
        {
            ["phase"] = s.Phase,
            ["label"] = s.Label,
            ["node"] = s.NodeClass,
            ["step"] = s.Step,
            ["steps"] = s.Steps,
            ["seconds"] = Math.Round((DateTimeOffset.Now - s.Since).TotalSeconds)
        };
    }

    /// <summary>Hooks the generation's raw backend messages (chained after any existing handler, e.g. the API's raw forwarding).</summary>
    public static void Attach(T2IParamInput input)
    {
        Action<string, byte[]> previous = input.ReceiveRawBackendData;
        input.ReceiveRawBackendData = (type, data) =>
        {
            previous?.Invoke(type, data);
            if (type == "comfy_websocket")
            {
                try
                {
                    Receive(data);
                }
                catch (Exception ex)
                {
                    Logs.Verbose($"[H3 Phase] could not read a ComfyUI message: {ex.Message}");
                }
            }
        };
    }

    static void Receive(byte[] data)
    {
        if (data is null || data.Length < 10 || data[0] != (byte)'{')
        {
            return; // binary previews and outputs
        }
        JObject json = JObject.Parse(Encoding.UTF8.GetString(data));
        JObject body = json["data"] as JObject;
        switch ($"{json["type"]}")
        {
            case "execution_start":
                runningPrompt = $"{body?["prompt_id"]}";
                LoadGraph(runningPrompt);
                Set("prepare", "準備中");
                break;
            case "execution_cached":
                break;
            case "executing":
                string node = $"{body?["node"]}";
                if (node == "")
                {
                    Set("finishing", "收尾：存檔中");
                    Graphs.TryRemove($"{body?["prompt_id"]}", out _);
                    return;
                }
                runningNode = node;
                string cls = ClassOf($"{body?["prompt_id"]}", node);
                (string phase, string label) = Describe(cls);
                Set(phase, label, cls);
                break;
            case "progress":
                int value = body?["value"]?.Value<int>() ?? 0;
                int max = body?["max"]?.Value<int>() ?? 0;
                State s = current;
                if (max <= 1 || max >= 12345 || s is null)
                {
                    return; // 12345+ are Swarm's output markers
                }
                if (s.Phase is "sample" or "sample_load")
                {
                    Set("sample", $"取樣 第 {value}/{max} 步", s.NodeClass, value, max);
                }
                else
                {
                    Set(s.Phase, $"{BaseLabel(s.Phase, s.Label)}（{value}/{max}）", s.NodeClass, value, max);
                }
                break;
            case "execution_success":
            case "execution_error":
            case "execution_interrupted":
                Clear();
                break;
        }
    }

    static string BaseLabel(string phase, string label)
    {
        int cut = label.IndexOf('（');
        return cut > 0 ? label[..cut] : label;
    }

    static void LoadGraph(string promptId)
    {
        if (string.IsNullOrEmpty(promptId) || Graphs.ContainsKey(promptId))
        {
            return;
        }
        ComfyUIAPIAbstractBackend backend = Program.Backends.RunningBackendsOfType<ComfyUIAPIAbstractBackend>().FirstOrDefault();
        if (backend is null)
        {
            return;
        }
        string address = backend.APIAddress;
        _ = Task.Run(async () =>
        {
            try
            {
                using CancellationTokenSource cancel = Utilities.TimedCancel(TimeSpan.FromSeconds(5));
                JObject queue = JObject.Parse(await Utilities.UtilWebClient.GetStringAsync($"{address}/queue", cancel.Token));
                foreach (JArray item in (queue["queue_running"] as JArray ?? []).Concat(queue["queue_pending"] as JArray ?? []).OfType<JArray>())
                {
                    if ($"{item[1]}" != promptId || item[2] is not JObject graph)
                    {
                        continue;
                    }
                    Graphs[promptId] = graph.Properties().ToDictionary(p => p.Name, p => $"{p.Value["class_type"]}");
                    // Relabel the node already running, which started before the graph arrived.
                    State s = current;
                    if (s is not null && s.NodeClass is null && s.Phase == "node" && runningNode is not null && Graphs[promptId].TryGetValue(runningNode, out string cls))
                    {
                        (string phase, string label) = Describe(cls);
                        Set(phase, label, cls);
                    }
                }
                while (Graphs.Count > 8)
                {
                    Graphs.TryRemove(Graphs.Keys.First(), out _);
                }
            }
            catch (Exception ex)
            {
                Logs.Verbose($"[H3 Phase] could not read the ComfyUI queue: {ex.Message}");
            }
        });
    }

    static string ClassOf(string promptId, string node)
    {
        if (Graphs.TryGetValue(string.IsNullOrEmpty(promptId) ? runningPrompt ?? "" : promptId, out Dictionary<string, string> graph) && graph.TryGetValue(node, out string cls))
        {
            return cls;
        }
        return null;
    }

    /// <summary>Phase id and Chinese label for a ComfyUI node class. Sampler nodes start as "loading the model to the GPU": ComfyUI moves the
    /// diffusion model in only when sampling begins, and the first progress message turns it into "sampling step n/N".</summary>
    public static (string phase, string label) Describe(string cls)
    {
        if (cls is null)
        {
            return ("node", "處理中");
        }
        string c = cls.ToLowerInvariant();
        if (c.Contains("ksampler") || c.Contains("samplercustom") || c == "swarmksampler")
        {
            return ("sample_load", "把模型載入 GPU");
        }
        if (c.Contains("loader") || c.Contains("loadmodel") || c.Contains("checkpoint"))
        {
            return ("load", "從硬碟讀取模型檔");
        }
        if (c.Contains("textencode") || c.Contains("conditioning") || c.Contains("referencetovideo") || c.Contains("imagetovideo")
            || c.Contains("collectreferences") || c.Contains("addkeyframes") || c.Contains("addguide") || c.Contains("textgenerate"))
        {
            return ("encode", "文字編碼器理解提示詞");
        }
        if (c.Contains("vaedecode") || c.Contains("decode"))
        {
            return ("decode", "解碼成畫面");
        }
        if (c.Contains("upscale"))
        {
            return ("upscale", "放大");
        }
        if (c.Contains("vaeencode") || c.Contains("loadimage") || c.Contains("loadvideo") || c.Contains("resize") || c.Contains("inputimage"))
        {
            return ("input", "準備輸入圖片／影片");
        }
        if (c.Contains("videocombine") || c.Contains("saveanimation") || c.Contains("savevideo") || c.Contains("createvideo"))
        {
            return ("save", "編碼影片並存檔");
        }
        if (c.Contains("save") || c.Contains("preview") || c.Contains("output"))
        {
            return ("save", "存檔");
        }
        return ("node", "處理中");
    }
}
