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
    private string lastGroupHit = "";

    public SessionState State { get; private set; }
    public IReadOnlyList<Node> Nodes => kernel?.Nodes ?? [];
    public IReadOnlyList<Node> AllNodes => kernel?.AllNodes ?? [];
    public IReadOnlyDictionary<string, GroupStatus> GroupStatuses { get; private set; } =
        new Dictionary<string, GroupStatus>();
    public string Selected { get; private set; } = "";
    public string SelectedGroupId { get; private set; } = "";
    public long Generation { get; private set; }
    public EngineStatus EngineStatus { get; private set; } = new(new Dictionary<string, int>());
    public Traffic Traffic { get; private set; } = new();
    public bool Busy => gate.CurrentCount == 0;
    public string? ActiveProxyUrl => State == SessionState.Connected && kernel?.Alive == true ? kernel.ProxyUrl : null;

    private string CurrentWireTarget()
    {
        if (SelectedGroupId.Length > 0 && GroupStatuses.ContainsKey(SelectedGroupId))
            return "grp_" + SelectedGroupId;
        var match = Nodes.FirstOrDefault(item => item.Name == Selected);
        return match?.WireName ?? Selected;
    }

    public Task LoadAsync(Settings settings, CancellationToken cancellation, bool refresh = false) => RunAsync(async () =>
    {
        if (State is SessionState.Connected or SessionState.Blocked)
        {
            if (kernel?.Alive == true && kernel.SupportsHotReload && loaded is not null &&
                (loaded.Mihomo, loaded.Mode, loaded.Proxifyre, loaded.Egress) ==
                (settings.Mihomo, settings.Mode, settings.Proxifyre, settings.Egress))
            {
                await HotReloadKernelAsync(settings, cancellation, refresh);
                return;
            }
            throw new PathDialException("请先断开代理，再更改内核、引擎或网卡。");
        }
        if (kernel?.Alive == true && kernel.SupportsHotReload && loaded is not null &&
            (loaded.Mihomo, loaded.Mode, loaded.Proxifyre, loaded.Egress, loaded.ProbeUrl) ==
            (settings.Mihomo, settings.Mode, settings.Proxifyre, settings.Egress, settings.ProbeUrl))
        {
            await HotReloadKernelAsync(settings, cancellation, refresh);
            return;
        }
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
            await kernel!.SelectAsync(CurrentWireTarget(), false, cancellation);
            engine = await platform.StartAsync(settings, kernel, cancellation);
            loaded = settings;
            State = SessionState.Connected;
            GroupStatuses = kernel.GroupStatuses;
            lastGroupHit = SelectedGroupId.Length > 0 && GroupStatuses.TryGetValue(SelectedGroupId, out var status)
                ? status.ActiveSubscriptionId + ":" + status.ActiveNodeName : "";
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
        var match = Nodes.FirstOrDefault(item => item.Name == node);
        if (kernel is null || match is null)
            throw new PathDialException("请选择可用节点。");
        if (State == SessionState.Connected)
        {
            EnsureOnline(loaded!.Egress);
            try { await kernel.SelectAsync(match.WireName, true, cancellation); }
            catch
            {
                await BlockAsync();
                throw;
            }
        }
        Selected = match.Name;
        SelectedGroupId = "";
        lastGroupHit = "";
    }, cancellation);

    public Task SelectGroupAsync(string groupId, CancellationToken cancellation) => RunAsync(async () =>
    {
        if (kernel is null || string.IsNullOrWhiteSpace(groupId) || !GroupStatuses.ContainsKey(groupId))
            throw new PathDialException("该策略组暂无可用节点，请检查成员订阅是否已加载。");
        var wire = "grp_" + groupId;
        if (State == SessionState.Connected)
        {
            EnsureOnline(loaded!.Egress);
            try { await kernel.SelectAsync(wire, true, cancellation); }
            catch
            {
                await BlockAsync();
                throw;
            }
        }
        SelectedGroupId = groupId;
        lastGroupHit = GroupStatuses.TryGetValue(groupId, out var status)
            ? status.ActiveSubscriptionId + ":" + status.ActiveNodeName : "";
    }, cancellation);

    public Task RecoverAsync(CancellationToken cancellation) => RunAsync(() => RecoverCoreAsync(cancellation), cancellation);

    public async Task<IReadOnlyList<ActiveConnection>> ConnectionsAsync(CancellationToken cancellation)
    {
        IReadOnlyList<ActiveConnection> snapshot = [];
        await RunAsync(async () =>
        {
            if (State == SessionState.Connected && kernel is { Alive: true })
                snapshot = await kernel.ConnectionsAsync(cancellation);
        }, cancellation);
        return snapshot;
    }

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
        {
            Traffic = await kernel.TrafficAsync(cancellation);
            if (GroupStatuses.Count > 0)
            {
                var nextGroups = await kernel.RefreshGroupsAsync(cancellation);
                GroupStatuses = nextGroups;
                if (SelectedGroupId.Length > 0 && nextGroups.TryGetValue(SelectedGroupId, out var active))
                {
                    var hit = active.ActiveSubscriptionId + ":" + active.ActiveNodeName;
                    if (lastGroupHit.Length > 0 && hit.Length > 1 && hit != lastGroupHit)
                        await kernel.ResetConnectionsAsync(cancellation);
                    lastGroupHit = hit;
                }
            }
        }
        EngineStatus = await engine.UpdateProfilesAsync(settings.ActiveApps, cancellation);
    }, cancellation);

    public Task UpdateAppsAsync(Settings settings, CancellationToken cancellation) => RunAsync(async () =>
    {
        if (engine is null) return;
        var previous = loaded!;
        var reload = !SameRoutes(previous, settings);
        try
        {
            if (reload) await HotReloadKernelAsync(settings, cancellation, false);
            EngineStatus = await engine.UpdateProfilesAsync(settings.ActiveApps, cancellation);
            loaded = settings;
        }
        catch
        {
            if (reload)
            {
                try
                {
                    await HotReloadKernelAsync(previous, CancellationToken.None, false);
                    EngineStatus = await engine.UpdateProfilesAsync(previous.ActiveApps, CancellationToken.None);
                }
                catch { await BlockAsync(); }
            }
            throw;
        }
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
            (loaded.Subscription, loaded.Mihomo, loaded.Mode, loaded.Proxifyre, loaded.Egress, loaded.ProbeUrl, loaded.CurrentPresetId) ==
            (settings.Subscription, settings.Mihomo, settings.Mode, settings.Proxifyre, settings.Egress, settings.ProbeUrl, settings.CurrentPresetId) &&
            GroupsEqual(loaded.ActiveGroups, settings.ActiveGroups) && SameRoutes(loaded, settings))
            return;
        if (kernel?.Alive == true && kernel.SupportsHotReload && loaded is not null &&
            (loaded.Mihomo, loaded.Mode, loaded.Proxifyre, loaded.Egress) ==
            (settings.Mihomo, settings.Mode, settings.Proxifyre, settings.Egress))
        {
            await HotReloadKernelAsync(settings, cancellation, false);
            return;
        }
        await ReplaceKernelAsync(settings, cancellation);
    }

    private static bool SameRoutes(Settings a, Settings b)
    {
        static IEnumerable<(string, string, StrategyMember?, bool)> Routes(Settings s) =>
            s.ActiveApps.Where(app => app.Selected && app.HasRoute)
                .Select(app => (app.Path, app.RouteGroupId, app.RouteNode, app.RuleMode));
        return Routes(a).SequenceEqual(Routes(b));
    }

    private static bool GroupsEqual(IReadOnlyList<StrategyGroup> a, IReadOnlyList<StrategyGroup> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Id != b[i].Id || a[i].Name != b[i].Name || a[i].Mode != b[i].Mode ||
                a[i].Interval != b[i].Interval || a[i].Tolerance != b[i].Tolerance ||
                !a[i].Members.SequenceEqual(b[i].Members))
                return false;
        }
        return true;
    }

    private async Task HotReloadKernelAsync(Settings settings, CancellationToken cancellation, bool refresh)
    {
        EnsureOnline(settings.Egress);
        await kernel!.ReloadAsync(settings, cancellation, refresh);
        var selected = kernel.Nodes.FirstOrDefault(node => node.Name == settings.Node)?.Name ??
            kernel.Nodes.FirstOrDefault()?.Name;
        if (selected is null) throw new PathDialException("订阅没有可用节点。");
        GroupStatuses = kernel.GroupStatuses;
        Selected = selected;
        SelectedGroupId = settings.ActiveGroupId.Length > 0 && GroupStatuses.ContainsKey(settings.ActiveGroupId)
            ? settings.ActiveGroupId : "";
        lastGroupHit = SelectedGroupId.Length > 0 && GroupStatuses.TryGetValue(SelectedGroupId, out var st)
            ? st.ActiveSubscriptionId + ":" + st.ActiveNodeName : "";
        loaded = settings;
        Generation++;
        if (State == SessionState.Connected)
            await kernel.SelectAsync(CurrentWireTarget(), true, cancellation);
        else if (State == SessionState.Blocked)
            await kernel.SelectAsync("REJECT", true, cancellation);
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
        GroupStatuses = replacement.GroupStatuses;
        Selected = selected;
        SelectedGroupId = settings.ActiveGroupId.Length > 0 && GroupStatuses.ContainsKey(settings.ActiveGroupId)
            ? settings.ActiveGroupId : "";
        lastGroupHit = SelectedGroupId.Length > 0 && GroupStatuses.TryGetValue(SelectedGroupId, out var st)
            ? st.ActiveSubscriptionId + ":" + st.ActiveNodeName : "";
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
        await kernel.SelectAsync(CurrentWireTarget(), true, cancellation);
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
        SelectedGroupId = "";
        lastGroupHit = "";
        GroupStatuses = new Dictionary<string, GroupStatus>();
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
