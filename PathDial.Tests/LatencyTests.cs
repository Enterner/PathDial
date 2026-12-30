using System.Collections.Concurrent;
using PathDial.Core;

namespace PathDial.Tests;

public sealed class LatencyTests
{
    [Fact]
    public async Task StoppingBatchLeavesRunningProbesAndDiscardsQueue()
    {
        using var stop = new CancellationTokenSource();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var scheduler = new LatencyScheduler(async (_, token) =>
        {
            Interlocked.Increment(ref calls);
            await release.Task.WaitAsync(token);
            return 30;
        });
        var batch = scheduler.TestAllAsync(Enumerable.Range(1, 200).Select(i => new Node($"n{i}", "TCP")).ToArray(), stop.Token);
        await UntilAsync(() => Volatile.Read(ref calls) > 0);
        stop.Cancel();
        await batch.WaitAsync(TimeSpan.FromSeconds(3));
        release.SetResult();
        await UntilAsync(() => scheduler.Get("n1") is not null);
        Assert.InRange(calls, 1, 32);
        Assert.Null(scheduler.Get("n200"));
    }

    [Fact]
    public async Task AutoPrioritizesCurrentAndImmediatelyRefillsFromLatestViewport()
    {
        var started = new ConcurrentQueue<string>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var scheduler = new LatencyScheduler(async (node, token) =>
        {
            started.Enqueue(node.Name);
            await release.Task.WaitAsync(token);
            return 20;
        });
        var names = Enumerable.Range(0, 1000).Select(i => new Node(i.ToString(), "TCP")).ToArray();
        scheduler.Schedule(names[200], names.Skip(100).Take(10), enabled: true);
        scheduler.Schedule(names[200], names.Skip(500).Take(10), enabled: true);
        await UntilAsync(() => started.Count == 6);
        Assert.Equal(new[] { "100", "101", "102", "103", "104", "200" }, started.Order().ToArray());
        release.SetResult();
        await UntilAsync(() => scheduler.Get("200") is not null && scheduler.Get("509") is not null);
        scheduler.Schedule(names[200], names.Take(10), enabled: false);
        Assert.Equal(16, started.Count);
        Assert.DoesNotContain("105", started);
    }

    [Fact]
    public async Task RetryCadenceUsesTimeAndKeepsPriorReading()
    {
        var clock = new FakeClock();
        var calls = 0;
        using var scheduler = new LatencyScheduler((_, _) =>
            Task.FromResult(Interlocked.Increment(ref calls) == 1 ? null : (int?)50), clock);
        var node = new Node("current", "TCP");
        await scheduler.TestAsync(node);
        Assert.Null(scheduler.Get(node.Name)!.Milliseconds);
        clock.Advance(14);
        scheduler.Schedule(node, [], true);
        Assert.Equal(1, calls);
        clock.Advance(1);
        scheduler.Schedule(node, [], true);
        await UntilAsync(() => scheduler.Get(node.Name)?.Milliseconds == 50);
        clock.Advance(4);
        scheduler.Schedule(node, [], true);
        Assert.Equal(2, calls);
        clock.Advance(1);
        scheduler.Schedule(node, [], true);
        await UntilAsync(() => Volatile.Read(ref calls) == 3);
    }

    [Fact]
    public async Task ResetDiscardsLateResultAndBatchLimitsTotalConcurrency()
    {
        var old = new TaskCompletionSource<int?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var begin = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new SemaphoreSlim(0);
        var started = 0;
        using var scheduler = new LatencyScheduler(async (node, token) =>
        {
            if (node.Name == "old") { begin.TrySetResult(); return await old.Task; }
            Interlocked.Increment(ref started);
            await release.WaitAsync(token);
            return 42;
        });
        var pending = scheduler.TestAsync(new("old", "TCP"));
        await begin.Task.WaitAsync(TimeSpan.FromSeconds(5));
        scheduler.Reset();
        var nodes = Enumerable.Range(0, 12).Select(i => new Node(i.ToString(), "TCP")).ToArray();
        var batch = scheduler.TestAllAsync(nodes);
        await UntilAsync(() => Volatile.Read(ref started) == 11);
        scheduler.Schedule(new("ignored", "TCP"), [], true);
        old.SetResult(900);
        await pending;
        Assert.Null(scheduler.Get("old"));
        release.Release(12);
        await batch.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(12, started);
        Assert.All(nodes, node => Assert.Equal(42, scheduler.Get(node.Name)?.Milliseconds));
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(20, timeout.Token);
    }

    private sealed class FakeClock : TimeProvider
    {
        private DateTimeOffset time = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => time;
        public void Advance(int seconds) => time = time.AddSeconds(seconds);
    }
}
