using Newtonsoft.Json.Linq;
using SwarmUI.Accounts;
using SwarmUI.WebAPI;

namespace H3Studio.Extensions;

/// <summary>The single GPU, shared by every H3 Studio job (storyboard videos, keyframes, single images and clips).
/// Jobs run one at a time in the order they asked; the queue is visible so the UI can show "N ahead of you" and what is running.</summary>
public static class GpuQueue
{
    public class Entry
    {
        public string ID;
        /// <summary>storyboard, keyframes, image, video</summary>
        public string Kind;
        public string Title;
        public string UserID;
        public DateTimeOffset Queued = DateTimeOffset.Now;
        public DateTimeOffset? Started;
        /// <summary>Live progress of the running job: which part (image, frame or shot) is being made, out of how many,
        /// and how far SwarmUI says that part is (Node: whole workflow 0..1, Step: the current node, e.g. sampling steps).</summary>
        public int Part, Parts = 1;
        public double Node, Step;
        /// <summary>The whole job, 0..1: finished parts plus the current one.</summary>
        public double Percent => Parts <= 0 ? 0 : Math.Clamp((Part + Node) / Parts, 0, 1);
        internal TaskCompletionSource Turn = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    static readonly object Sync = new();
    static readonly List<Entry> Waiting = [];
    static Entry Running;

    /// <summary>Waits for this job's turn on the GPU. Dispose the result when the job is done (also on failure or cancel).</summary>
    public static async Task<IDisposable> Enter(string id, string kind, string title, string userId, CancellationToken cancel)
    {
        Entry entry = new() { ID = id, Kind = kind, Title = title, UserID = userId };
        lock (Sync)
        {
            if (Running is null)
            {
                Running = entry;
                entry.Started = DateTimeOffset.Now;
                entry.Turn.TrySetResult();
            }
            else
            {
                Waiting.Add(entry);
            }
        }
        try
        {
            await entry.Turn.Task.WaitAsync(cancel);
        }
        catch (OperationCanceledException)
        {
            lock (Sync)
            {
                if (Running == entry)
                {
                    Next();
                }
                Waiting.Remove(entry);
            }
            throw;
        }
        return new Release(entry);
    }

    /// <summary>Hands the GPU to the next waiting job. Caller holds Sync.</summary>
    static void Next()
    {
        Running = null;
        if (Waiting.Count > 0)
        {
            Running = Waiting[0];
            Waiting.RemoveAt(0);
            Running.Started = DateTimeOffset.Now;
            Running.Turn.TrySetResult();
        }
    }

    class Release(Entry entry) : IDisposable
    {
        int done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref done, 1) == 1)
            {
                return;
            }
            lock (Sync)
            {
                if (Running == entry)
                {
                    Next();
                }
                else
                {
                    Waiting.Remove(entry);
                }
            }
        }
    }

    /// <summary>The running entry for this job, or null.</summary>
    public static Entry RunningEntry(string id)
    {
        lock (Sync)
        {
            return Running?.ID == id ? Running : null;
        }
    }

    /// <summary>Same as T2IAPI.GenerateText2Image (returns {"images": [...]} or {"error": ...}), but records SwarmUI's live progress
    /// on this job's queue entry, so the UI can show real progress: part (0-based) of parts is the image, frame or shot being made.</summary>
    public static async Task<JObject> Generate(string id, Session session, JObject input, int part, int parts)
    {
        Entry entry = RunningEntry(id);
        if (entry is not null)
        {
            entry.Part = part;
            entry.Parts = Math.Max(1, parts);
            entry.Node = 0;
            entry.Step = 0;
        }
        List<JObject> outputs = [];
        void take(JObject obj)
        {
            if (obj is null)
            {
                return;
            }
            if (obj["gen_progress"] is JObject progress)
            {
                if (entry is not null)
                {
                    entry.Node = progress.Value<double?>("overall_percent") ?? entry.Node;
                    entry.Step = progress.Value<double?>("current_percent") ?? entry.Step;
                }
                return;
            }
            lock (outputs)
            {
                outputs.Add(obj);
            }
        }
        try
        {
            await T2IAPI.GenT2I_Internal(session, (1, input, new T2IAPI.SharedGenT2IData(), 0), take, false);
        }
        finally
        {
            ComfyPhase.Clear();
        }
        Dictionary<int, string> images = [];
        HashSet<int> discards = [];
        foreach (JObject obj in outputs)
        {
            if (obj.ContainsKey("error"))
            {
                return obj;
            }
            if (obj.TryGetValue("image", out JToken image) && obj.TryGetValue("batch_index", out JToken index))
            {
                images[(int)index] = $"{image}";
            }
            if (obj.TryGetValue("discard_indices", out JToken discard))
            {
                discards.UnionWith(discard.Values<int>());
            }
        }
        if (entry is not null)
        {
            entry.Node = 1;
            entry.Step = 1;
        }
        return new JObject() { ["images"] = new JArray(images.Where(kv => !discards.Contains(kv.Key)).Select(kv => kv.Value).ToArray()) };
    }

    /// <summary>How many jobs are ahead of this one: 0 = running now, -1 = not in the queue.</summary>
    public static int Position(string id)
    {
        lock (Sync)
        {
            if (Running?.ID == id)
            {
                return 0;
            }
            int index = Waiting.FindIndex(e => e.ID == id);
            return index < 0 ? -1 : index + 1;
        }
    }

    /// <summary>The running job (first, if any) and the waiting ones in order.</summary>
    public static List<Entry> Snapshot()
    {
        lock (Sync)
        {
            List<Entry> list = Running is null ? [] : [Running];
            list.AddRange(Waiting);
            return list;
        }
    }
}
