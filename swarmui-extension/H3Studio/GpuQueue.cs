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
