namespace PathDial.Core;

public sealed record LatencyReading(int? Milliseconds, DateTimeOffset CheckedAt);

public sealed class LatencyScheduler(
    Func<Node, CancellationToken, Task<int?>> probe, TimeProvider? clock = null) : IDisposable
{
    private const int AutoLimit = 6;
    private const int TotalLimit = 12;
    private readonly TimeProvider time = clock ?? TimeProvider.System;
    private readonly object sync = new();
    private readonly Dictionary<string, LatencyReading> readings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Task> pending = new(StringComparer.Ordinal);
    private CancellationTokenSource lifetime = new();
    private int generation;
    private int running;
    private Node? selected;
    private Node[] viewport = [];
    private bool batching;
    private bool disposed;

    public event Action<string, LatencyReading>? Changed;

    public LatencyReading? Get(string node)
    {
        lock (sync) return readings.GetValueOrDefault(node);
    }

    public void Reset()
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            generation++;
            lifetime.Cancel();
            lifetime.Dispose();
            lifetime = new();
            readings.Clear();
            pending.Clear();
            selected = null;
            viewport = [];
        }
    }

    public void Schedule(Node? current, IEnumerable<Node> visible, bool enabled)
    {
        lock (sync)
        {
            if (disposed) return;
            selected = enabled ? current : null;
            viewport = enabled ? visible.ToArray() : [];
            FillViewport();
        }
    }

    private void FillViewport()
    {
        if (batching || disposed || running >= AutoLimit) return;
        if (selected is not null && IsDue(selected, true)) Start(selected);
        foreach (var node in viewport)
        {
            if (running >= AutoLimit) break;
            if (node.Name != selected?.Name && IsDue(node, false)) Start(node);
        }
    }

    public async Task TestAsync(Node node)
    {
        int version;
        lock (sync) version = generation;
        while (true)
        {
            Task work;
            bool started;
            lock (sync)
            {
                if (disposed || version != generation) return;
                if (pending.TryGetValue(node.Name, out var existing))
                {
                    work = existing;
                    started = true;
                }
                else if (running < TotalLimit)
                {
                    work = Start(node);
                    started = true;
                }
                else
                {
                    work = pending.Count > 0 ? Task.WhenAny(pending.Values) : Task.Delay(20);
                    started = false;
                }
            }
            await work;
            if (started) return;
        }
    }

    public async Task TestAllAsync(IReadOnlyList<Node> nodes, CancellationToken stopQueue = default)
    {
        int batchGeneration;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (batching) return;
            batching = true;
            batchGeneration = generation;
        }
        try
        {
            var queue = new Queue<Node>(nodes.DistinctBy(node => node.Name));
            while (true)
            {
                Task[] active;
                lock (sync)
                {
                    if (batchGeneration != generation || disposed || stopQueue.IsCancellationRequested) return;
                    while (queue.Count > 0 && running < TotalLimit)
                    {
                        var node = queue.Dequeue();
                        if (!pending.ContainsKey(node.Name)) Start(node);
                    }
                    active = pending.Values.ToArray();
                }
                if (active.Length == 0)
                {
                    if (queue.Count == 0) break;
                    await Task.Delay(20);
                }
                else
                {
                    try { await Task.WhenAny(active).WaitAsync(stopQueue).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (stopQueue.IsCancellationRequested) { return; }
                }
            }
        }
        finally
        {
            lock (sync)
            {
                batching = false;
                if (generation != batchGeneration) FillViewport();
            }
        }
    }

    private bool IsDue(Node node, bool current)
    {
        if (pending.ContainsKey(node.Name)) return false;
        if (!readings.TryGetValue(node.Name, out var reading)) return true;
        var seconds = current ? (reading.Milliseconds is null ? 15 : 5) :
            (reading.Milliseconds is null ? 30 : 15);
        return time.GetUtcNow() - reading.CheckedAt >= TimeSpan.FromSeconds(seconds);
    }

    private Task Start(Node node)
    {
        var version = generation;
        var cancellation = lifetime.Token;
        running++;
        var task = Task.Run(async () =>
        {
            int? delay = null;
            try { delay = await probe(node, cancellation).ConfigureAwait(false); }
            catch (Exception) { }
            finally
            {
                lock (sync)
                {
                    running--;
                    if (version == generation && !disposed)
                    {
                        pending.Remove(node.Name);
                        if (!cancellation.IsCancellationRequested)
                        {
                            var reading = new LatencyReading(delay, time.GetUtcNow());
                            readings[node.Name] = reading;
                            Changed?.Invoke(node.Name, reading);
                        }
                    }
                    FillViewport();
                }
            }
        });
        pending[node.Name] = task;
        return task;
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            lifetime.Cancel();
            lifetime.Dispose();
        }
    }
}
