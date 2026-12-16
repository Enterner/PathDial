namespace PathDial.Core;

public sealed class Session(ISessionPlatform platform) : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1);
    private IKernel? kernel;
    private ITakeover? engine;
    private IAsyncDisposable? ownership;
    private Settings? loaded;
    private readonly object probeSync = new();
    private CancellationTokenSource kernelLifetime = new();
    private bool disposed;

    public SessionState State { get; private set; }
    public IReadOnlyList<Node> Nodes => kernel?.Nodes ?? [];
    public string Selected { get; private set; } = "";
    public long Generation { get; private set; }
    public EngineStatus EngineStatus { get; private set; } = new(new Dictionary<string, int>());
    public Traffic Traffic { get; private set; } = new();
    public bool Busy => gate.CurrentCount == 0;

    public Task LoadAsync(Settings settings, CancellationToken cancellation, bool refresh = false) => RunAsync(async () =>
    {
        if (State is SessionState.Connected or SessionState.Blocked)
            throw new PathDialException("请先断开代理，再更改订阅、内核或网卡。");
        await ReplaceKernelAsync(settings, cancellation, refresh);
    }, cancellation);

    public Task StartAsync(Settings settings, CancellationToken cancellation) => RunAsync(async () =>
    {
        if (engine is not null)
            return;
        ownership = await platform.AcquireAsync(settings.Mode, cancellation);
        try
        {
            await EnsureKernelAsync(settings, cancellation);
            EnsureOnline(settings.Egress);
            await kernel!.SelectAsync(Selected, false, cancellation);
            engine = await platform.StartAsync(settings, kernel, cancellation);
            loaded = settings;
            State = SessionState.Connected;
        }
        catch
        {
            try
            {
                if (kernel?.Alive == true) await BlockAsync();
                await StopAsyncCore();
            }
            finally { State = SessionState.Faulted; }
            throw;
        }
    }, cancellation);

    public Task StopAsync(CancellationToken cancellation) => RunAsync(StopAsyncCore, cancellation);

    public Task SelectAsync(string node, CancellationToken cancellation) => RunAsync(async () =>
    {
        if (kernel is null || !Nodes.Any(item => item.Name == node))
            throw new PathDialException("请选择可用节点。");
        if (State == SessionState.Connected)
        {
            EnsureOnline(loaded!.Egress);
            try { await kernel.SelectAsync(node, true, cancellation); }
            catch
            {
                await BlockAsync();
                throw;
            }
        }
        Selected = node;
    }, cancellation);

    public Task RecoverAsync(CancellationToken cancellation) => RunAsync(() => RecoverCoreAsync(cancellation), cancellation);

    public Task TickAsync(Settings settings, CancellationToken cancellation) => RunAsync(async () =>
    {
        if (engine is null)
            return;
        if (kernel?.Alive != true && State != SessionState.Blocked)
            await BlockAsync();
        var online = platform.IsOnline(loaded!.Egress);
        if (State == SessionState.Connected && !online)
            await BlockAsync();
        else if (State == SessionState.Blocked && online && settings.AutoRecoverEgress && kernel?.Alive == true)
            await RecoverCoreAsync(cancellation);
        if (State == SessionState.Connected && kernel is not null)
            Traffic = await kernel.TrafficAsync(cancellation);
        EngineStatus = await engine.UpdateAsync(settings.Apps.Where(app => app.Selected).ToArray(), cancellation);
    }, cancellation);

    public Task UpdateAppsAsync(Settings settings, CancellationToken cancellation) => RunAsync(async () =>
    {
        if (engine is not null)
            EngineStatus = await engine.UpdateAsync(settings.Apps.Where(app => app.Selected).ToArray(), cancellation);
    }, cancellation);

    public async Task<int?> ProbeAsync(Node node, CancellationToken cancellation)
    {

        IKernel backend;
        CancellationTokenSource linked;
        lock (probeSync)
        {
            if (kernel is not { } current || State == SessionState.Blocked)
                return null;
            backend = current;
            linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, kernelLifetime.Token);
        }
        using (linked) return await backend.ProbeAsync(node, linked.Token);
    }

    private async Task EnsureKernelAsync(Settings settings, CancellationToken cancellation)
    {
        if (kernel?.Alive == true && loaded is not null &&
            (loaded.Subscription, loaded.Mihomo, loaded.Mode, loaded.Proxifyre, loaded.Egress, loaded.ProbeUrl) ==
            (settings.Subscription, settings.Mihomo, settings.Mode, settings.Proxifyre, settings.Egress, settings.ProbeUrl))
            return;
        await ReplaceKernelAsync(settings, cancellation);
    }

    private async Task ReplaceKernelAsync(Settings settings, CancellationToken cancellation, bool refresh = false)
    {
        EnsureOnline(settings.Egress);
        var replacement = await platform.LoadAsync(settings, cancellation, refresh);
        var selected = replacement.Nodes.FirstOrDefault(node => node.Name == settings.Node)?.Name ??
            replacement.Nodes.FirstOrDefault()?.Name;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (selected is null) throw new PathDialException("订阅没有可用节点。");
            await ClearKernelAsync();
        }
        catch
        {
            await replacement.DisposeAsync();
            throw;
        }
        lock (probeSync) kernel = replacement;
        loaded = settings;
        Selected = selected;
        State = SessionState.Disconnected;
    }

    private void EnsureOnline(string adapter)
    {
        if (!platform.IsOnline(adapter))
            throw new PathDialException($"固定出口「{adapter}」离线。");
    }

    private async Task RecoverCoreAsync(CancellationToken cancellation)
    {
        if (State != SessionState.Blocked || kernel is null)
            return;
        EnsureOnline(loaded!.Egress);
        if (!kernel.Alive)
            throw new PathDialException("内核已退出。请先断开代理再重新连接。");
        await kernel.SelectAsync(Selected, true, cancellation);
        State = SessionState.Connected;
    }

    private async Task BlockAsync()
    {
        State = SessionState.Blocked;
        Traffic = new();
        if (kernel is null)
            return;
        try { await kernel.SelectAsync("REJECT", true, CancellationToken.None); }
        catch { await kernel.DisposeAsync(); }
    }

    private async Task StopAsyncCore()
    {
        if (kernel?.Alive == true && (engine is not null || State == SessionState.Connected))
            await BlockAsync();
        try
        {
            if (engine is not null)
                await engine.DisposeAsync();
        }
        finally
        {
            engine = null;
            if (ownership is not null)
                await ownership.DisposeAsync();
            ownership = null;
            State = SessionState.Disconnected;
            Traffic = new();
            EngineStatus = new(new Dictionary<string, int>());
        }
    }

    private async Task ClearKernelAsync()
    {
        Generation++;
        IKernel? previous;
        CancellationTokenSource previousLifetime;
        lock (probeSync)
        {
            previous = kernel;
            kernel = null;
            previousLifetime = kernelLifetime;
            kernelLifetime = new();
        }
        await previousLifetime.CancelAsync();
        previousLifetime.Dispose();
        Selected = "";
        if (previous is not null)
            await previous.DisposeAsync();
    }

    private async Task RunAsync(Func<Task> task, CancellationToken cancellation)
    {
        await gate.WaitAsync(cancellation);
        try { ObjectDisposedException.ThrowIf(disposed, this); await task(); }
        finally { gate.Release(); }
    }

    public Task ResetAsync(CancellationToken cancellation) => RunAsync(async () =>
    {
        await StopAsyncCore();
        await ClearKernelAsync();
    }, cancellation);

    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync();
        try
        {
            if (disposed)
                return;
            disposed = true;
            try { await StopAsyncCore(); }
            finally
            {
                await ClearKernelAsync();
                kernelLifetime.Dispose();
            }
        }
        finally { gate.Release(); }
    }
}
