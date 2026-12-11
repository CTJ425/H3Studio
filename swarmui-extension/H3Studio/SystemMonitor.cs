using Newtonsoft.Json.Linq;
using SwarmUI.Accounts;
using SwarmUI.Core;
using SwarmUI.Utils;
using SwarmUI.WebAPI;
using System.IO;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace H3Studio.Extensions;

/// <summary>Live load of this machine for the H3 Studio monitor page: CPU, RAM, disk (from /proc), the Arc GPU (xe driver: sysfs and per-process fdinfo counters),
/// the local LLM (llama.cpp slots) and the H3 Studio GPU queue. Samples once a second while someone is watching, and stops a minute after the last request.</summary>
public static class SystemMonitor
{
    public const int HistoryLength = 90;

    public class Sample
    {
        public long T;
        public double Cpu, Gpu, VramGB, PowerW, TokensPerSecond, DiskReadMBs, DiskWriteMBs;
    }

    public class LlmRequest
    {
        public DateTimeOffset Time;
        public int PromptTokens, OutputTokens;
        public double Seconds, TokensPerSecond;
    }

    static readonly object Sync = new();
    static readonly LinkedList<Sample> History = new();
    static readonly LinkedList<LlmRequest> Requests = new();
    static JObject Latest = new();
    static DateTimeOffset LastAsked = DateTimeOffset.MinValue;
    static Task Loop;

    // ---------- CPU, RAM, disk ----------

    static (long idle, long total) lastCpu;
    static (long read, long write) lastDisk;
    static long lastDiskAt;

    static (long idle, long total) ReadCpu()
    {
        string[] parts = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        long[] values = [.. parts.Skip(1).Select(long.Parse)];
        return (values[3] + values[4], values.Take(8).Sum());
    }

    static readonly Lazy<(string model, int cores, int threads)> CpuInfo = new(() =>
    {
        string[] lines = File.ReadAllLines("/proc/cpuinfo");
        string model = lines.FirstOrDefault(l => l.StartsWith("model name"))?.Split(':', 2)[1].Trim() ?? "CPU";
        int cores = lines.Where(l => l.StartsWith("physical id") || l.StartsWith("core id")).Chunk(2).Select(c => string.Join("|", c)).Distinct().Count();
        return (model, Math.Max(1, cores), Environment.ProcessorCount);
    });

    static (long read, long write) ReadDisk()
    {
        long read = 0, write = 0;
        foreach (string line in File.ReadLines("/proc/diskstats"))
        {
            string[] p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length > 9 && Regex.IsMatch(p[2], @"^(nvme\d+n\d+|sd[a-z]+|vd[a-z]+)$"))
            {
                read += long.Parse(p[5]) * 512;
                write += long.Parse(p[9]) * 512;
            }
        }
        return (read, write);
    }

    static Dictionary<string, long> ReadMeminfo() => File.ReadLines("/proc/meminfo").Select(l => l.Split(':', 2)).Where(p => p.Length == 2)
        .ToDictionary(p => p[0], p => long.TryParse(p[1].Trim().Split(' ')[0], out long kb) ? kb * 1024 : 0);

    // ---------- GPU (Intel xe) ----------

    static readonly Lazy<(string device, string pdev, string hwmon, string name)> Gpu = new(() =>
    {
        foreach (string card in Directory.GetDirectories("/sys/class/drm", "card*").Where(d => Regex.IsMatch(Path.GetFileName(d), @"^card\d+$")).Order())
        {
            string device = Path.Combine(card, "device");
            string driver = Directory.Exists(Path.Combine(device, "driver")) ? Path.GetFileName(new DirectoryInfo(Path.Combine(device, "driver")).ResolveLinkTarget(true)?.FullName ?? "") : "";
            if (driver != "xe")
            {
                continue;
            }
            string pdev = Path.GetFileName(new DirectoryInfo(device).ResolveLinkTarget(true)?.FullName ?? "");
            string hwmon = Directory.Exists(Path.Combine(device, "hwmon")) ? Directory.GetDirectories(Path.Combine(device, "hwmon")).FirstOrDefault() : null;
            return (device, pdev, hwmon, "Intel Arc B580");
        }
        return (null, null, null, null);
    });

    static double vramTotalGB = 12;
    static long lastEnergy, lastEnergyAt;
    static long lastIdleMs, lastIdleAt;
    /// <summary>fdinfo files of processes holding the GPU, refreshed every 10 s.</summary>
    static List<string> gpuFds = [];
    static long gpuFdsAt;
    static Dictionary<string, (long busy, long total)> lastCycles = [];

    static string ReadText(string path) => File.Exists(path) ? File.ReadAllText(path).Trim() : null;
    static long ReadLong(string path) => long.TryParse(ReadText(path), out long v) ? v : -1;

    static void FindGpuFds(string pdev)
    {
        List<string> found = [];
        foreach (string proc in Directory.EnumerateDirectories("/proc").Where(d => Regex.IsMatch(Path.GetFileName(d), @"^\d+$")))
        {
            try
            {
                foreach (string fd in Directory.EnumerateFiles(Path.Combine(proc, "fdinfo")))
                {
                    string text = File.ReadAllText(fd);
                    if (text.Contains("drm-driver:\txe") && text.Contains(pdev))
                    {
                        found.Add(fd);
                    }
                }
            }
            catch
            {
                // other users' processes are not readable: fine, the GPU work runs in ours
            }
        }
        gpuFds = found;
    }

    /// <summary>Compute/render engine busy % and VRAM in use, summed over the processes holding the GPU (one entry per DRM client).</summary>
    static (double load, double vramGB, bool ok) ReadGpuClients(string pdev, long now)
    {
        if (now - gpuFdsAt > 10_000 || gpuFds.Count == 0)
        {
            FindGpuFds(pdev);
            gpuFdsAt = now;
        }
        Dictionary<string, (long busy, long total)> cycles = [];
        long vram = 0;
        foreach (string fd in gpuFds)
        {
            string text;
            try
            {
                text = File.ReadAllText(fd);
            }
            catch
            {
                continue;
            }
            Dictionary<string, string> f = text.Split('\n').Select(l => l.Split(':', 2)).Where(p => p.Length == 2).GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.First()[1].Trim());
            if (!f.TryGetValue("drm-client-id", out string client) || cycles.ContainsKey(client))
            {
                continue;
            }
            long Value(string key) => f.TryGetValue(key, out string v) && long.TryParse(v.Split(' ')[0], out long n) ? n : 0;
            vram += Value("drm-resident-vram0") * 1024;
            long busy = Math.Max(Value("drm-cycles-ccs"), Value("drm-cycles-rcs"));
            cycles[client] = (busy, Math.Max(Value("drm-total-cycles-ccs"), Value("drm-total-cycles-rcs")));
        }
        double load = 0;
        bool ok = false;
        foreach ((string client, (long busy, long total)) in cycles)
        {
            if (lastCycles.TryGetValue(client, out (long busy, long total) before) && total > before.total)
            {
                load += (double)(busy - before.busy) / (total - before.total);
                ok = true;
            }
        }
        lastCycles = cycles;
        return (Math.Clamp(load * 100, 0, 100), vram / 1e9, ok);
    }

    static JObject SampleGpu(long now, Sample sample)
    {
        (string device, string pdev, string hwmon, string name) = Gpu.Value;
        if (device is null)
        {
            return null;
        }
        JObject gpu = new() { ["name"] = name };
        (double load, double vramGB, bool ok) = ReadGpuClients(pdev, now);
        string gt = Path.Combine(device, "tile0", "gt0");
        if (!ok)
        {
            // No client counters yet: fall back to how much of the time the GPU was awake.
            long idle = ReadLong(Path.Combine(gt, "gtidle", "idle_residency_ms"));
            load = lastIdleAt > 0 && idle >= 0 ? Math.Clamp(100 - 100.0 * (idle - lastIdleMs) / Math.Max(1, now - lastIdleAt), 0, 100) : 0;
            (lastIdleMs, lastIdleAt) = (idle, now);
        }
        gpu["load"] = Math.Round(load, 1);
        gpu["vram_used_gb"] = Math.Round(vramGB, 2);
        gpu["vram_total_gb"] = vramTotalGB;
        gpu["freq_mhz"] = ReadLong(Path.Combine(gt, "freq0", "act_freq"));
        gpu["freq_max_mhz"] = ReadLong(Path.Combine(gt, "freq0", "max_freq"));
        sample.Gpu = gpu["load"].Value<double>();
        sample.VramGB = gpu["vram_used_gb"].Value<double>();
        if (hwmon is not null)
        {
            foreach (string label in Directory.GetFiles(hwmon, "temp*_label"))
            {
                string which = ReadText(label);
                if (which is "pkg" or "vram")
                {
                    gpu[$"temp_{which}"] = ReadLong(label.Replace("_label", "_input")) / 1000.0;
                }
            }
            long energy = ReadLong(Path.Combine(hwmon, "energy1_input"));
            if (energy >= 0)
            {
                if (lastEnergyAt > 0 && now > lastEnergyAt)
                {
                    sample.PowerW = Math.Round((energy - lastEnergy) / 1000.0 / (now - lastEnergyAt), 1);
                    gpu["power_w"] = sample.PowerW;
                }
                (lastEnergy, lastEnergyAt) = (energy, now);
            }
            long cap = ReadLong(Path.Combine(hwmon, "power1_cap"));
            if (cap > 0)
            {
                gpu["power_cap_w"] = cap / 1e6;
            }
            long fan = ReadLong(Path.Combine(hwmon, "fan1_input"));
            if (fan >= 0)
            {
                gpu["fan_rpm"] = fan;
            }
        }
        return gpu;
    }

    // ---------- LLM (llama.cpp) ----------

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };
    static string llmTask;
    static int llmDecoded, llmPrompt;
    static long llmDecodedAt;
    static DateTimeOffset llmTaskStart;
    static long llmGenStartAt;

    static async Task<JToken> LlmGet(StoryboardPlanner.LlmSettings settings, string path)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, $"{settings.url.TrimEnd('/')}/{path}");
        if (!string.IsNullOrWhiteSpace(settings.api_key))
        {
            request.Headers.Authorization = new("Bearer", settings.api_key);
        }
        using HttpResponseMessage response = await Http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return JToken.Parse(await response.Content.ReadAsStringAsync());
    }

    static void FinishLlmRequest(long now)
    {
        if (llmTask is null)
        {
            return;
        }
        double seconds = (DateTimeOffset.Now - llmTaskStart).TotalSeconds;
        double genSeconds = llmGenStartAt > 0 ? (now - llmGenStartAt) / 1000.0 : 0;
        lock (Sync)
        {
            Requests.AddFirst(new LlmRequest() { Time = llmTaskStart, PromptTokens = llmPrompt, OutputTokens = llmDecoded, Seconds = Math.Round(seconds, 1), TokensPerSecond = genSeconds > 0.5 ? Math.Round(llmDecoded / genSeconds, 1) : 0 });
            while (Requests.Count > 12)
            {
                Requests.RemoveLast();
            }
        }
        llmTask = null;
    }

    static async Task<JObject> SampleLlm(long now, Sample sample)
    {
        StoryboardPlanner.LlmSettings settings = StoryboardPlanner.LoadSettings();
        JObject llm = new() { ["state"] = "offline" };
        JArray models = (await LlmGet(settings, "models"))["data"] as JArray ?? [];
        JToken active = models.FirstOrDefault(m => $"{m["status"]?["value"]}" is "loaded" or "loading");
        if (active is null)
        {
            FinishLlmRequest(now);
            llm["state"] = "unloaded";
            return llm;
        }
        string model = $"{active["id"]}";
        llm["model"] = model;
        if ($"{active["status"]["value"]}" == "loading")
        {
            llm["state"] = "loading";
            return llm;
        }
        JObject slot = ((await LlmGet(settings, $"slots?model={Uri.EscapeDataString(model)}")) as JArray)?.FirstOrDefault() as JObject;
        if (slot is null)
        {
            llm["state"] = "idle";
            return llm;
        }
        int ctx = slot["n_ctx"]?.Value<int>() ?? 0;
        llm["ctx_total"] = ctx;
        bool busy = slot["is_processing"]?.Value<bool>() ?? false;
        string task = $"{slot["id_task"]}";
        int prompt = slot["n_prompt_tokens"]?.Value<int>() ?? 0, processed = slot["n_prompt_tokens_processed"]?.Value<int>() ?? 0;
        int decoded = (slot["next_token"] as JArray)?.FirstOrDefault()?["n_decoded"]?.Value<int>() ?? 0;
        if (busy && task != llmTask)
        {
            FinishLlmRequest(now);
            (llmTask, llmTaskStart, llmDecoded, llmDecodedAt, llmGenStartAt) = (task, DateTimeOffset.Now, 0, now, 0);
        }
        if (!busy)
        {
            FinishLlmRequest(now);
            llm["state"] = "idle";
            return llm;
        }
        llmPrompt = prompt;
        if (decoded > 0 && llmGenStartAt == 0)
        {
            llmGenStartAt = now;
        }
        double speed = now > llmDecodedAt && decoded >= llmDecoded ? (decoded - llmDecoded) * 1000.0 / (now - llmDecodedAt) : 0;
        (llmDecoded, llmDecodedAt) = (decoded, now);
        sample.TokensPerSecond = Math.Round(speed, 1);
        llm["state"] = decoded == 0 ? "reading" : "generating";
        llm["tokens_per_second"] = sample.TokensPerSecond;
        llm["prompt_tokens"] = prompt;
        llm["prompt_processed"] = processed;
        llm["output_tokens"] = decoded;
        llm["max_tokens"] = slot["params"]?["n_predict"]?.Value<int>() ?? -1;
        llm["ctx_used"] = prompt + decoded;
        return llm;
    }

    // ---------- loop ----------

    static async Task SampleOnce()
    {
        long now = Environment.TickCount64;
        Sample sample = new() { T = DateTimeOffset.Now.ToUnixTimeMilliseconds() };
        JObject result = new() { ["time"] = DateTimeOffset.Now };
        try
        {
            (long idle, long total) cpu = ReadCpu();
            double cpuLoad = lastCpu.total > 0 && cpu.total > lastCpu.total ? 100.0 * (1 - (double)(cpu.idle - lastCpu.idle) / (cpu.total - lastCpu.total)) : 0;
            lastCpu = cpu;
            sample.Cpu = Math.Round(cpuLoad, 1);
            result["cpu"] = new JObject() { ["load"] = sample.Cpu, ["model"] = CpuInfo.Value.model, ["cores"] = CpuInfo.Value.cores, ["threads"] = CpuInfo.Value.threads };
            Dictionary<string, long> mem = ReadMeminfo();
            result["ram"] = new JObject() { ["used_gb"] = Math.Round((mem["MemTotal"] - mem["MemAvailable"]) / 1e9, 1), ["total_gb"] = Math.Round(mem["MemTotal"] / 1e9, 1) };
            (long read, long write) disk = ReadDisk();
            if (lastDiskAt > 0 && now > lastDiskAt)
            {
                sample.DiskReadMBs = Math.Round((disk.read - lastDisk.read) / 1e6 / ((now - lastDiskAt) / 1000.0), 1);
                sample.DiskWriteMBs = Math.Round((disk.write - lastDisk.write) / 1e6 / ((now - lastDiskAt) / 1000.0), 1);
            }
            (lastDisk, lastDiskAt) = (disk, now);
            result["disk"] = new JObject() { ["read_mbs"] = sample.DiskReadMBs, ["write_mbs"] = sample.DiskWriteMBs };
        }
        catch (Exception ex)
        {
            result["cpu_error"] = ex.Message;
        }
        try
        {
            result["gpu"] = SampleGpu(now, sample);
        }
        catch (Exception ex)
        {
            result["gpu_error"] = ex.Message;
        }
        try
        {
            result["llm"] = await SampleLlm(now, sample);
        }
        catch (Exception ex)
        {
            result["llm"] = new JObject() { ["state"] = "offline", ["error"] = ex.Message };
        }
        lock (Sync)
        {
            History.AddLast(sample);
            while (History.Count > HistoryLength)
            {
                History.RemoveFirst();
            }
            Latest = result;
        }
    }

    static async Task RunLoop()
    {
        try
        {
            using HttpClient comfy = new() { Timeout = TimeSpan.FromSeconds(3) };
            JObject stats = JObject.Parse(await comfy.GetStringAsync("http://127.0.0.1:8188/system_stats"));
            if (stats["devices"]?.FirstOrDefault()?["vram_total"]?.Value<double>() is double total && total > 0)
            {
                vramTotalGB = Math.Round(total / 1e9, 1);
            }
        }
        catch
        {
            // ComfyUI may be restarting; keep the 12 GB default
        }
        while (DateTimeOffset.Now - LastAsked < TimeSpan.FromSeconds(60) && !Program.GlobalProgramCancel.IsCancellationRequested)
        {
            long start = Environment.TickCount64;
            try
            {
                await SampleOnce();
            }
            catch (Exception ex)
            {
                Logs.Debug($"[H3 Monitor] sample failed: {ex.Message}");
            }
            await Task.Delay(Math.Max(100, 1000 - (int)(Environment.TickCount64 - start)));
        }
    }

    static string Elapsed(DateTimeOffset? from, DateTimeOffset? to) => from is null ? null : $"{((to ?? DateTimeOffset.Now) - from.Value).TotalSeconds:0}";

    /// <summary>Recent jobs of every kind for this user, newest first.</summary>
    static JArray RecentJobs(Session session)
    {
        List<(DateTimeOffset created, JObject job)> all = [];
        foreach (StoryboardRunner.Job j in StoryboardRunner.Jobs.Values.Where(j => j.UserID == session.User.UserID))
        {
            all.Add((j.Created, new JObject() { ["kind"] = "storyboard", ["id"] = j.ID, ["title"] = j.Title, ["state"] = j.State, ["progress"] = $"{j.Clips.Count}/{j.Shots.Count} 鏡", ["created"] = j.Created, ["seconds"] = Elapsed(j.Created, j.Finished) }));
        }
        foreach (KeyframeGenerator.Job j in KeyframeGenerator.Jobs.Values.Where(j => j.UserID == session.User.UserID))
        {
            all.Add((j.Created, new JObject() { ["kind"] = "keyframes", ["id"] = j.ID, ["title"] = "關鍵影格", ["state"] = j.State, ["progress"] = $"{j.Todo.Count(i => i < j.Frames.Count && j.Frames[i] is not null)}/{j.Todo.Count} 張", ["created"] = j.Created }));
        }
        foreach (GenerateJobs.Job j in GenerateJobs.Jobs.Values.Where(j => j.UserID == session.User.UserID))
        {
            all.Add((j.Created, new JObject() { ["kind"] = j.Kind, ["id"] = j.ID, ["title"] = j.Title, ["state"] = j.State, ["progress"] = j.Kind == "image" ? $"{j.Outputs.Count}/{j.Count} 張" : $"{j.Seconds:0.#} 秒", ["created"] = j.Created, ["seconds"] = Elapsed(j.Started, j.Finished) }));
        }
        return new JArray(all.OrderByDescending(a => a.created).Take(10).Select(a => a.job));
    }

    [API.APIDescription("Live machine load for the H3 Studio monitor: CPU, RAM, disk, GPU (load, VRAM, temperature, power), the local LLM (state, tokens/s, context), the GPU queue, recent jobs and a short history.", "\"now\": {...}, \"history\": [...]")]
    public static async Task<JObject> H3StudioSystemStats(Session session,
        [API.APIParameter("true = only the live values and the GPU queue (no history, requests or recent jobs), for the small floating indicator.")] bool compact = false)
    {
        LastAsked = DateTimeOffset.Now;
        lock (Sync)
        {
            if (Loop is null || Loop.IsCompleted)
            {
                Loop = Task.Run(RunLoop);
            }
        }
        for (int i = 0; i < 25 && Latest.Count == 0; i++)
        {
            await Task.Delay(100); // first call: wait for the first sample
        }
        JObject result;
        lock (Sync)
        {
            result = new JObject()
            {
                ["now"] = Latest.DeepClone(),
                ["history"] = compact ? new JArray() : JArray.FromObject(History),
                ["llm_requests"] = compact ? new JArray() : JArray.FromObject(Requests)
            };
        }
        result["queue"] = new JArray(GpuQueue.Snapshot().Select(e => new JObject() { ["kind"] = e.Kind, ["id"] = e.ID, ["title"] = e.UserID == session.User.UserID ? e.Title : "（其他使用者）", ["queued"] = e.Queued, ["started"] = e.Started, ["percent"] = e.Started is null ? 0 : Math.Round(e.Percent, 3), ["part"] = e.Part, ["parts"] = e.Parts, ["step"] = Math.Round(e.Step, 3) }));
        result["comfy"] = ComfyPhase.ToJson();
        result["recent"] = compact ? new JArray() : RecentJobs(session);
        return result;
    }
}
