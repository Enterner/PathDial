using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Threading;
using PathDial.Core;
using PathDial.Windows;

namespace PathDial.Desktop;

public abstract class Bindable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}

public sealed class NodeRow(Node node, string? groupId = null, string? subtitle = null, bool compact = false) : Bindable
{
    public Node Node { get; } = node;
    public string? GroupId { get; } = groupId;
    public bool IsGroup => GroupId is not null;
    public string Name => Node.Name;
    private bool compactName = compact;
    public string DisplayName => IsGroup ? Node.Name : Settings.FormatNodeName(Node.Name, compactName);
    internal void SetCompact(bool value)
    {
        if (compactName == value) return;
        compactName = value;
        Changed(nameof(DisplayName));
    }
    public string Protocol => subtitle ?? (Node.Provider is null ? Node.Protocol : $"{Node.Protocol} · {Node.Provider}");
    private bool favorite;
    public bool Favorite
    {
        get => favorite;
        set { favorite = value; Changed(); Changed(nameof(Star)); }
    }
    public string Star => Favorite ? "★" : "☆";
    public bool Failed => LastReading is { Milliseconds: null };
    public LatencyReading? LastReading { get; private set; }
    private readonly Queue<int?> history = new();
    public string History => history.Count == 0 ? "暂无记录" :
        $"最近 {history.Count} 次（毫秒） · {string.Join(" / ", history.Select(v => v?.ToString() ?? "超时"))}";
    public void Record(LatencyReading reading)
    {
        LastReading = reading;
        if (history.Count == 8) history.Dequeue();
        history.Enqueue(reading.Milliseconds);
        Changed(nameof(History));
        Delay = reading.Milliseconds is int ms ? $"{ms} ms" : "超时";
    }
    private bool selected;
    private bool testing;
    private string delay = "测速";

    public bool Selected
    {
        get => selected;
        set { if (selected != value) { selected = value; Changed(); } }
    }

    public bool Testing
    {
        get => testing;
        set { if (testing != value) { testing = value; Changed(); } }
    }

    public string Delay
    {
        get => delay;
        set { if (delay != value) { delay = value; Changed(); } }
    }
}

public sealed class StrategyGroupRow(StrategyGroup group) : Bindable
{
    public StrategyGroup Group { get; private set; } = group;
    public string Id => Group.Id;
    public string Name => Group.Name;
    public string ModeLabel => StrategyMode.Label(Group.Mode);
    public int MemberCount => Group.Members.Count;
    private bool selected;
    private bool loading;
    private bool deleting;
    private string summary = "";

    public bool Selected
    {
        get => selected;
        set { if (selected != value) { selected = value; Changed(); } }
    }

    public bool Loading
    {
        get => loading;
        set { if (loading != value) { loading = value; Changed(); } }
    }

    public bool Deleting
    {
        get => deleting;
        set { if (deleting != value) { deleting = value; Changed(); } }
    }

    public string Summary
    {
        get => summary;
        set { if (summary != value) { summary = value; Changed(); } }
    }

    internal void Update(StrategyGroup value, bool isSelected, string liveSummary, bool isLoading = false, bool isDeleting = false)
    {
        Group = value;
        Changed(nameof(Name));
        Changed(nameof(ModeLabel));
        Changed(nameof(MemberCount));
        Selected = isSelected;
        Loading = isLoading;
        Deleting = isDeleting;
        Summary = liveSummary;
    }
}

public sealed class AppRow(AppProfile app, Action<AppRow, bool> toggle) : Bindable
{
    public AppProfile App { get; private set; } = app;
    public string Name => App.Name;
    public string Path => App.Path;
    public bool Chosen
    {
        get => App.Selected;
        set { if (App.Selected != value) toggle(this, value); }
    }

    private string status = "未接管";
    public string Status { get => status; set { if (status != value) { status = value; Changed(); } } }

    internal void Set(AppProfile value)
    {
        App = value;
        Changed(nameof(Chosen));
        Changed(nameof(Name));
        Changed(nameof(Path));
    }
}

public sealed class RuleRow(SubnetRule rule, Action<RuleRow, bool> toggle) : Bindable
{
    public SubnetRule Rule { get; private set; } = rule;
    public string Title => string.IsNullOrWhiteSpace(Rule.Name) ? Rule.Subnet : Rule.Name;
    public string Description => $"{Rule.Subnet}  ·  {Rule.Interface}  ·  " +
        (Rule.Mode == SubnetRule.Restrict ? "网卡专网限制" : "网段强制绑定");
    public bool Chosen
    {
        get => Rule.Enabled;
        set { if (Rule.Enabled != value) toggle(this, value); }
    }

    internal void Set(SubnetRule value)
    {
        Rule = value;
        Changed(nameof(Chosen));
        Changed(nameof(Title));
        Changed(nameof(Description));
    }
}

public sealed record Choice(string Key, string Name)
{
    public override string ToString() => Name;
}

public sealed class SubscriptionRow(SubscriptionProfile profile, bool current, DateTime? updated, SubscriptionUsage? usage = null,
    bool loading = false, bool removing = false)
{
    internal SubscriptionProfile Profile => profile;
    public bool Current => current;
    public bool Loading => loading;
    public bool Removing => removing;
    public string Action => current ? "刷新" : "使用";
    private string Location => !profile.Source.Remote ? Path.GetFileName(profile.Source.Value) :
        Subscription.TryWebUri(profile.Source.Value, out var uri) ? uri.Host : "远程订阅";
    public string Title => profile.Name.Length > 0 ? profile.Name : Location;
    public string Details => profile.Source.Remote
        ? (profile.Name.Length > 0 ? Location : "远程订阅") +
            (updated is { } time ? $" · 更新于 {time:yyyy-MM-dd HH:mm}" : " · 尚未缓存")
        : profile.Source.Value;
    public string UsageText => usage?.Summary() ?? "";
    public bool HasUsage => UsageText.Length > 0;
}

internal sealed class Command(Func<Task> run, Func<bool>? enabled = null) : ICommand
{
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => enabled?.Invoke() ?? true;
    public async void Execute(object? parameter) => await run();
    internal void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public sealed class ViewModel : Bindable, IAsyncDisposable
{
    private readonly SettingsStore store;
    private readonly WindowsPlatform platform;
    private readonly Session session;
    private readonly SubnetManager subnets;
    private readonly LatencyScheduler scheduler;
    private readonly Dispatcher dispatcher;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string, NodeRow> rows = new(StringComparer.Ordinal);
    private readonly bool demo;
    private readonly Command[] commands;
    private Settings settings;
    private int page;
    private long displayedGeneration = -1;
    private NodeRow? visualSelection;
    private bool linkOnline = true;
    private bool busy;
    private string? busyTag;
    private bool ticking;
    private bool testing;
    private string? testingTag;
    private bool loadingRunningApps;
    private bool autoStart;
    private bool demoConnected;
    private bool closing;
    private string search = "";
    private string status;
    private string subnetStatus = "尚未应用网段规则。";
    private string diagnostics = "正在检查权限与驱动…";
    private IReadOnlyList<NodeRow> filteredNodes = [];
    private IReadOnlyList<Choice> adapters = [];
    private NodeRow[] nodes = [];
    private NodeRow[] dropdownItems = [];
    private StrategyGroupRow[] strategyGroups = [];
    private Task? pending;
    private Task? tickTask;

    public event Action<string, string>? TrayNotice;

    internal ViewModel(SettingsStore store, Settings initial, string message, Dispatcher dispatcher, bool demo)
    {
        this.store = store;
        this.dispatcher = dispatcher;
        this.demo = demo;
        settings = initial.Mode == EngineMode.ProxiFyre ? initial : initial with { Mode = EngineMode.ProxiFyre };
        status = message;
        platform = new(store);
        session = new(platform);
        subnets = new(platform, store);
        scheduler = new(demo ? DemoProbeAsync : session.ProbeAsync);
        scheduler.Changed += OnLatency;
        ToggleCommand = new Command(() => RunAsync(ToggleAsync, tag: "toggle"), () => !busy && (IsActive || HasNodes || settings.Subscription is not null || demo));
        RecoverCommand = new Command(() => RunAsync(async token => { await session.RecoverAsync(token); Status = "代理已恢复。"; }, tag: "recover"), () => !busy && IsBlocked);
        TestOneCommand = new Command(() => TestAsync(false), () => !busy && !testing && SelectedRow is not null && !IsBlocked && LinkOnline);
        TestAllCommand = new Command(() =>
        {
            if (batchStop is null) return TestAsync(true);
            batchStop.Cancel();
            return Task.CompletedTask;
        }, () => batchStop is not null || (!busy && !testing && filteredNodes.Count > 0 && !IsBlocked && LinkOnline));
        AdapterCommand = new Command(() => RunAsync(RefreshAdaptersAsync, tag: "adapters"), () => !busy);
        DiagnosticsCommand = new Command(() => RunAsync(RefreshDiagnosticsAsync, tag: "diagnostics"), () => !busy);
        ApplySubnetCommand = new Command(() => RunAsync(async token =>
        {
            if (demo) SubnetStatus = "演示规则已应用。";
            else SubnetStatus = await subnets.ApplyAsync(settings.SubnetRules, token);
            Persist(settings with { SubnetActive = true });
            Status = SubnetStatus;
        }, subnetOperation: true, tag: "apply-subnet"), () => !busy);
        ClearSubnetCommand = new Command(() => RunAsync(async token =>
        {
            if (!demo) await subnets.ClearAsync(token);
            Persist(settings with { SubnetActive = false });
            SubnetStatus = "网段规则已释放。";
            Status = SubnetStatus;
        }, subnetOperation: true, tag: "clear-subnet"), () => !busy);
        commands = [ (Command)ToggleCommand, (Command)RecoverCommand, (Command)TestOneCommand, (Command)TestAllCommand,
            (Command)AdapterCommand, (Command)DiagnosticsCommand,
            (Command)ApplySubnetCommand, (Command)ClearSubnetCommand ];
        foreach (var app in settings.ActiveApps) Apps.Add(new(app, ToggleApp));
        FilterApps();
        foreach (var rule in settings.SubnetRules) Rules.Add(new(rule, ToggleRule));
        SyncStrategyGroupRows();
        if (demo)
        {
            nodes = Enumerable.Range(1, 1000).Select(index => new NodeRow(new(index == 2
                ? "区域 02 · 备用中转节点 · 超长节点名称用于检查窗口缩放时的显示效果 · 节点二"
                : $"区域 {index:D3} · 演示节点", index % 2 == 0 ? "Shadowsocks" : "VLESS"),
                compact: settings.CompactNodeNames)).ToArray();
            foreach (var row in nodes) rows.Add(row.Name, row);
            settings = settings with { Node = nodes[0].Name };
            Filter();
            RebuildDropdownItems();
            ShowSelected();
        }
        SetAdapters([]);
        linkOnline = demo || platform.IsOnline(Egress);
    }

    public ICommand ToggleCommand { get; }
    public ICommand RecoverCommand { get; }
    public ICommand TestOneCommand { get; }
    public ICommand TestAllCommand { get; }
    public ICommand AdapterCommand { get; }
    public ICommand DiagnosticsCommand { get; }
    public ICommand ApplySubnetCommand { get; }
    public ICommand ClearSubnetCommand { get; }
    public ObservableCollection<AppRow> Apps { get; } = [];
    private string appSearch = "";
    private bool independentOnly;
    private IReadOnlyList<AppRow> filteredApps = [];
    public IReadOnlyList<AppRow> FilteredApps => filteredApps;
    public string AppSearch
    {
        get => appSearch;
        set { if (appSearch != value) { appSearch = value; Changed(); FilterApps(); } }
    }
    public bool IndependentOnly
    {
        get => independentOnly;
        set { if (independentOnly != value) { independentOnly = value; Changed(); FilterApps(); } }
    }
    private void FilterApps()
    {
        var term = appSearch.Trim();
        var next = Apps.Where(row => (!independentOnly || row.App.HasRoute) &&
            (term.Length == 0 || row.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             row.Path.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             row.Status.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (filteredApps.SequenceEqual(next)) return;
        filteredApps = next;
        Changed(nameof(FilteredApps));
    }
    public ObservableCollection<RuleRow> Rules { get; } = [];
    public IReadOnlyList<Choice> Engines { get; } =
    [
        new(EngineMode.ProxiFyre, "ProxiFyre 透明分流"),
        new(EngineMode.Launch, "代理启动应用")
    ];
    public IReadOnlyList<Choice> Adapters => adapters;
    public IReadOnlyList<NodeRow> Nodes => nodes;
    public IReadOnlyList<NodeRow> DropdownItems => dropdownItems;
    public IReadOnlyList<NodeRow> FilteredNodes => filteredNodes;
    public IReadOnlyList<StrategyGroupRow> StrategyGroups => strategyGroups;
    public bool HasStrategyGroups => strategyGroups.Length > 0;
    public bool HasOtherPresetGroups => settings.EffectivePresets.Any(p => p.Id != settings.ActivePreset.Id && p.Groups.Count > 0);
    public IReadOnlyList<Choice> Presets => settings.EffectivePresets.Select(p => new Choice(p.Id, p.Name)).ToArray();
    public string ActivePresetName => settings.ActivePreset.Name;
    public string CurrentPresetId
    {
        get => settings.ActivePreset.Id;
        set
        {
            if (!closing && !busy && value is not null && value != settings.ActivePreset.Id)
                _ = SwitchPresetAsync(value);
        }
    }
    public string ActiveGroupId => demo ? settings.ActiveGroupId : session.SelectedGroupId;
    public NodeRow? SelectedRow => ActiveGroupId.Length > 0 ? null : rows.GetValueOrDefault(demo ? settings.Node : session.Selected);
    internal NodeRow? LocateTarget
    {
        get
        {
            if (SelectedRow is { } row) return row;
            if (!demo && session.GroupStatuses.TryGetValue(ActiveGroupId, out var group) &&
                group.ActiveSubscriptionId == FavoriteScope && rows.TryGetValue(group.ActiveNodeName, out var hit)) return hit;
            Status = NodeLabel;
            return null;
        }
    }
    public NodeRow? SelectedDropdownRow => ActiveGroupId.Length > 0
        ? dropdownItems.FirstOrDefault(item => item.GroupId == ActiveGroupId)
        : SelectedRow;
    public string NodeLabel
    {
        get
        {
            if (ActiveGroupId.Length > 0 && settings.ActiveGroups.FirstOrDefault(g => g.Id == ActiveGroupId) is { } group)
            {
                if (!demo && session.GroupStatuses.TryGetValue(group.Id, out var st) && st.ActiveNodeName.Length > 0)
                    return $"{group.Name} → {Settings.FormatNodeName(st.ActiveNodeName, settings.CompactNodeNames)}";
                return group.Name;
            }
            return SelectedRow?.DisplayName ?? EmptyNodesMessage;
        }
    }
    public string EmptyNodesMessage => settings.Subscription is null ? "在「网络与设置」中添加订阅" :
        busy ? "正在加载节点…" : "订阅已保存，可在「网络与设置」中刷新";
    public string CurrentDelay
    {
        get
        {
            if (ActiveGroupId.Length > 0)
            {
                if (!demo && session.GroupStatuses.TryGetValue(ActiveGroupId, out var st) && st.Delay is int ms)
                    return $"{ms} ms";
                return "—";
            }
            return SelectedRow?.Delay ?? "—";
        }
    }
    public bool HasNodes => nodes.Length > 0 || strategyGroups.Length > 0;
    public bool IsActive => demo ? demoConnected : session.State is SessionState.Connected or SessionState.Blocked;
    internal string? ActiveProxyUrl => demo ? null : session.ActiveProxyUrl;
    public bool IsBlocked => session.State == SessionState.Blocked;
    public bool CanConfigure => !closing && !busy && !IsActive;
    public bool CanManageSubscriptions => !closing && !busy;
    public string AppHint => "新应用默认关闭。关闭代理会保留应用和线路设置，未指定线路时跟随全局。";
    public bool CanEditApps => !closing && !busy;
    public bool HasNoSubscriptions => settings.Subscription is null;
    public bool LinkOnline => linkOnline;
    private DateTime nextRestore;
    private bool subnetApplied;
    private DateTime nextSubnetRestore;
    private bool SubnetRestorePending => !demo && !subnetApplied && settings.SubnetRules.Any(rule => rule.Enabled);
    private bool RestorePending => !demo && settings.ProxyActive && !IsActive && settings.Subscription is not null;
    public bool CanProbe => !closing && !busy && !IsBlocked && LinkOnline;
    public string PowerLabel => IsActive ? "断开代理" : RestorePending ? "取消恢复" : "开启代理";
    public string StateText => RestorePending ? "等待恢复" : demoConnected ? "已连接" : session.State switch
    {
        SessionState.Connected => "已连接",
        SessionState.Blocked => "代理已阻断",
        SessionState.Faulted => "连接失败",
        _ => "未连接"
    };
    public string EngineMessage => IsBlocked ? LinkOnline ? "请手动恢复代理。" : "固定出口离线，已阻断代理。" :
        demoConnected ? "演示连接" : session.EngineStatus.Message.Length != 0 ? session.EngineStatus.Message :
        IsActive ? Engines.First(mode => mode.Key == Mode).Name : "选择节点与应用后开启代理";
    public string Outlet => Egress.Length == 0 ? "系统默认" : $"{Egress} · {(LinkOnline ? "在线" : "离线")}";
    private long lastUpload, lastDownload;
    private DateTime lastTrafficAt;
    private long upSpeedBps, downSpeedBps;
    private readonly long[] downHistory = new long[24];
    private readonly long[] upHistory = new long[24];
    private int historyCursor;

    public string ConnectionCount => demo ? "18" : session.Traffic.Count.ToString();
    public string Upload => demo ? "128.4 MiB" : FormatBytes(session.Traffic.Upload);
    public string Download => demo ? "1.42 GiB" : FormatBytes(session.Traffic.Download);
    public string UpSpeed => demo ? "1.8 MB/s" : FormatSpeed(upSpeedBps);
    public string DownSpeed => demo ? "14.6 MB/s" : FormatSpeed(downSpeedBps);
    public System.Windows.Media.StreamGeometry DownSparklinePoints => BuildSparkline(downHistory, 320, 56, closed: false);
    public System.Windows.Media.StreamGeometry DownSparklineArea => BuildSparkline(downHistory, 320, 56, closed: true);
    public System.Windows.Media.StreamGeometry UpSparklinePoints => BuildSparkline(upHistory, 320, 56, closed: false);

    public string Theme
    {
        get => ThemeManager.Normalize(settings.Theme);
        set
        {
            var next = ThemeManager.Normalize(value);
            if (next == Theme) return;
            SavePreference(settings with { Theme = next });
            ThemeManager.Apply(next);
            Changed();
            Changed(nameof(IsThemeGraphite));
            Changed(nameof(IsThemeObsidian));
            Changed(nameof(IsThemeLight));
        }
    }
    public bool IsThemeGraphite => Theme == ThemeManager.Graphite;
    public bool IsThemeObsidian => Theme == ThemeManager.Obsidian;
    public bool IsThemeLight => Theme == ThemeManager.Light;
    public string MihomoPath => settings.Mihomo;
    public string ProxiFyrePath => settings.Proxifyre;
    public bool IsToggling => busy && busyTag == "toggle";
    public bool IsRecovering => busy && busyTag == "recover";
    public bool IsTestingOne => testing && testingTag == "one";
    public bool IsTestingAll => testing && testingTag == "all";
    public bool IsApplyingSubnet => busy && busyTag == "apply-subnet";
    public bool IsClearingSubnet => busy && busyTag == "clear-subnet";
    public bool IsRefreshingAdapters => busy && busyTag == "adapters";
    public bool IsCheckingDiagnostics => busy && busyTag == "diagnostics";
    public bool IsAddingSubscription => busy && busyTag == "sub-add";
    public bool IsImportingSubscription => busy && busyTag == "sub-import";
    public bool IsSavingGroup => busy && busyTag == "group-add";
    public bool IsImportingGroup => busy && busyTag == "group-import";
    public bool IsLoadingRunningApps
    {
        get => loadingRunningApps;
        internal set { if (loadingRunningApps != value) { loadingRunningApps = value; Changed(); } }
    }
    public bool AutoStartElsewhere { get; private set; }
    public bool CanToggleAutoStart => !closing && !busy && !demo;
    public bool AutoStartEnabled
    {
        get => autoStart;
        set
        {
            if (demo || closing || busy || autoStart == value)
            {
                Changed();
                return;
            }
            _ = SetAutoStartAsync(value);
        }
    }
    public IEnumerable<SubscriptionRow> Subscriptions => settings.Profiles.Select(profile =>
    {
        var id = profile.EffectiveId;
        return new SubscriptionRow(profile, profile.Source == settings.Subscription,
            demo ? null : store.LastUpdated(profile.Source),
            demo ? null : store.Usage(profile.Source),
            busy && busyTag == $"sub:{id}",
            busy && busyTag == $"sub-del:{id}");
    });
    public string SubscriptionStatus => settings.Subscription is null
        ? "尚未添加订阅，支持远程 URL、本地 YAML、节点列表与 Base64。"
        : $"已保存 {1 + settings.OtherSubscriptions.Count} 个订阅 · " +
          (HasNodes ? $"当前 {nodes.Length} 个节点" : "当前订阅尚未加载") +
          (IsActive ? " · 支持连接中更新订阅" : "");
    private DateTime nextRefreshCheck;
    public IReadOnlyList<Choice> RefreshOptions { get; } =
        [new("0", "关闭"), new("6", "每 6 小时"), new("12", "每 12 小时"), new("24", "每 24 小时")];
    public string RefreshInterval
    {
        get => settings.RefreshHours.ToString();
        set
        {
            if (int.TryParse(value, out var hours) && hours is 0 or 6 or 12 or 24 && hours != settings.RefreshHours)
            {
                SavePreference(settings with { RefreshHours = hours });
                nextRefreshCheck = default;
            }
        }
    }
    public IReadOnlyList<string> ProbeUrls => Settings.ProbeUrls;
    public string ProbeUrl
    {
        get => settings.ProbeUrl;
        set
        {
            if (CanConfigure && value != ProbeUrl && ProbeUrls.Contains(value))
                _ = ReconfigureAsync(settings with { ProbeUrl = value });
        }
    }
    public string Diagnostics { get => diagnostics; private set { diagnostics = value; Changed(); } }
    public string Status { get => status; private set { if (status != value) { status = value; Changed(); } } }
    public string SubnetStatus { get => subnetStatus; private set { subnetStatus = value; Changed(); } }

    public int Page
    {
        get => page;
        set
        {
            if (page == value || value < 0) return;
            page = value;
            Changed();
            Changed(nameof(DashboardVisible)); Changed(nameof(NodesVisible)); Changed(nameof(AppsVisible));
            Changed(nameof(SubnetVisible)); Changed(nameof(SettingsVisible));
        }
    }

    public bool DashboardVisible => Page == 0;
    public bool NodesVisible => Page == 1;
    public bool AppsVisible => Page == 2;
    public bool SubnetVisible => Page == 3;
    public bool SettingsVisible => Page == 4;

    private CancellationTokenSource? batchStop;
    private bool favoritesOnly, hideFailed, sortDelay;
    public bool SortDelay
    {
        get => sortDelay;
        set { if (sortDelay != value) { sortDelay = value; Changed(); Filter(); } }
    }
    public bool FavoritesOnly
    {
        get => favoritesOnly;
        set { if (favoritesOnly != value) { favoritesOnly = value; Changed(); Filter(); } }
    }
    public bool HideFailed
    {
        get => hideFailed;
        set { if (hideFailed != value) { hideFailed = value; Changed(); Filter(); } }
    }
    public string NodeCount => $"{filteredNodes.Count} / {nodes.Length} 个节点";
    public string BatchLabel => batchStop is not null ? "停止排队" : filteredNodes.Count == nodes.Length ? "全部测速" : "测速筛选结果";
    private string FavoriteScope => settings.Profiles.FirstOrDefault()?.EffectiveId ?? "demo";

    internal void ToggleFavorite(NodeRow row)
    {
        if (!CanManageSubscriptions || !nodes.Contains(row)) return;
        var key = new StrategyMember(FavoriteScope, row.Name);
        var favorites = settings.FavoriteNodes.ToHashSet();
        if (!favorites.Remove(key)) favorites.Add(key);
        try { Persist(settings with { FavoriteNodes = favorites.ToArray() }); }
        catch (Exception error) { Status = Message(error); return; }
        row.Favorite = favorites.Contains(key);
        if (FavoritesOnly) Filter();
    }

    public string Search
    {
        get => search;
        set { if (search != value) { search = value; Changed(); Filter(); } }
    }

    public string Mode { get => settings.Mode; set { if (CanConfigure && value is not null && EngineMode.Known(value) && value != Mode)
        _ = ReconfigureAsync(settings with { Mode = value }); } }
    public string Egress => settings.Egress;
    public Choice? SelectedAdapter
    {
        get => adapters.FirstOrDefault(item => string.Equals(item.Key, Egress, StringComparison.OrdinalIgnoreCase));
        set
        {
            if (CanConfigure && value is not null && value != SelectedAdapter)
                _ = ReconfigureAsync(settings with { Egress = value.Key });
        }
    }

    public bool AutoRecover { get => settings.AutoRecoverEgress; set => SavePreference(settings with { AutoRecoverEgress = value }); }
    public bool NotifyDrop { get => settings.NotifyEgressDrop; set => SavePreference(settings with { NotifyEgressDrop = value }); }
    public bool MinimizeToTray { get => settings.MinimizeToTray; set => SavePreference(settings with { MinimizeToTray = value }); }
    public bool CompactNodeNames
    {
        get => settings.CompactNodeNames;
        set
        {
            SavePreference(settings with { CompactNodeNames = value });
            foreach (var row in nodes) row.SetCompact(settings.CompactNodeNames);
            Changed(nameof(NodeLabel));
            SyncStrategyGroupRows();
            RebuildDropdownItems();
        }
    }

    private void SavePreference(Settings next, [CallerMemberName] string? name = null)
    {
        try { if (!busy && !closing && next != settings) Persist(next); }
        catch (Exception error) { Status = Message(error); }
        Changed(name);
    }

    internal Task InitializeAsync() => RunAsync(async token =>
    {
        var discovery = DiscoverAdaptersAsync(token);
        var load = !demo && !RestorePending && settings.Subscription is not null ? LoadAsync(settings, token) : Task.CompletedTask;
        await Task.WhenAll(discovery, RefreshDiagnosticsAsync(token), load);
        if (!demo && settings.SubnetRules.Any(rule => rule.Enabled))
            await RestoreSubnetAsync(token);
        if (RestorePending) await RestoreProxyAsync(token);
    });

    private async Task RestoreSubnetAsync(CancellationToken token)
    {
        try
        {
            SubnetStatus = await subnets.ApplyAsync(settings.SubnetRules, token);
            subnetApplied = true;
            if (!settings.SubnetActive) Persist(settings with { SubnetActive = true });
            Status = SubnetStatus;
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            subnetApplied = false;
            nextSubnetRestore = DateTime.UtcNow.AddSeconds(15);
            SubnetStatus = $"自动恢复网段规则失败，15 秒后重试。{Message(error)}";
            Status = SubnetStatus;
        }
    }

    private async Task RestoreProxyAsync(CancellationToken token)
    {
        if (!LinkOnline)
        {
            Status = $"等待固定出口「{Egress}」上线后恢复代理。";
            return;
        }
        try
        {
            Status = "正在恢复上次代理连接…";
            // StartAsync also loads the subscription if the kernel is not ready yet.
            await Task.Run(() => session.StartAsync(settings, token), token);
            Persist(settings with { Node = session.Selected });
            Status = "已恢复上次代理连接。";
        }
        catch (Exception error) when (!token.IsCancellationRequested && !IsActive)
        {
            nextRestore = DateTime.UtcNow.AddSeconds(30);
            Status = $"自动恢复代理失败，30 秒后重试。{Message(error)}";
        }
    }

    private async Task DiscoverAdaptersAsync(CancellationToken token)
    {
        try { await RefreshAdaptersAsync(token); }
        catch (PathDialException error) { Status = error.Message; }
    }

    internal Task SetAutoStartAsync(bool enabled) => RunAsync(async token =>
    {
        await Task.Run(() => AutoStart.SetEnabled(enabled), token);
        autoStart = enabled;
        AutoStartElsewhere = false;
        Status = enabled ? "已开启开机自启。" : "已关闭开机自启。";
    }, tag: "autostart");

    internal Task SaveSubscriptionAsync(SubscriptionProfile profile, SubscriptionProfile? previous = null, string? tag = null) => RunAsync(async token =>
    {
        if (settings.Profiles.Any(item => item.Source == profile.Source && item.Source != previous?.Source))
            throw new PathDialException("该订阅已经保存，可以直接选择「使用」或「刷新」。");
        var normalized = profile.Id.Length > 0 ? profile : profile with { Id = previous?.EffectiveId ?? profile.EffectiveId };
        var profiles = previous is null ? settings.Profiles.Append(normalized) :
            settings.Profiles.Select(item => item.Source == previous.Source ? normalized : item);
        var next = settings.WithProfiles(profiles);
        var switching = next.Subscription != settings.Subscription;
        if (!switching || !HasNodes) Persist(next);
        if (switching) await LoadAsync(next, token);
        else
        {
            // Also cache newly added remote subscriptions in the background or reload so cross-sub nodes are ready.
            if (!demo && normalized.Source.Remote && store.LastUpdated(normalized.Source) is null)
            {
                try
                {
                    Status = "正在缓存新订阅节点…";
                    await Task.Run(() => store.PrefetchAsync(normalized.Source, token), token);
                    if (settings.Subscription is not null) await LoadAsync(next, token);
                }
                catch { /* Keep saved even if offline */ }
            }
            else if (!demo && !normalized.Source.Remote && settings.Subscription is not null)
            {
                await LoadAsync(next, token);
            }
            Status = previous is null ? "订阅已保存，点击「使用」切换。" : "订阅已更新。";
        }
        if (!demo && previous is not null && previous.Source != normalized.Source) store.RemoveCache(previous.Source);
    }, tag: tag);

    internal Task UseSubscriptionAsync(SubscriptionRow row) => RunAsync(async token =>
    {
        var next = row.Current ? settings : settings.WithProfiles(settings.Profiles.Prepend(row.Profile));
        if (!HasNodes && !row.Current) Persist(next);
        await LoadAsync(next, token, refresh: row.Current);
    }, tag: $"sub:{row.Profile.EffectiveId}");

    internal Task RemoveSubscriptionAsync(SubscriptionRow row) => RunAsync(async token =>
    {
        var next = settings.WithProfiles(settings.Profiles.Where(item => item.Source != row.Profile.Source));
        if (row.Current && next.Subscription is null && IsActive)
            throw new PathDialException("请先断开代理，再移除最后一个订阅。");
        if (next.Subscription is not null && !demo) await LoadAsync(next, token);
        else
        {
            if (!demo) await session.ResetAsync(token);
            Persist(next);
        }
        if (!demo) store.RemoveCache(row.Profile.Source);
        Status = "订阅已移除。";
    }, tag: $"sub-del:{row.Profile.EffectiveId}");

    private async Task LoadAsync(Settings requested, CancellationToken cancellation, bool refresh = false)
    {
        if (demo)
        {
            Persist(requested with { Node = settings.Node });
            Status = "演示订阅已加载。";
            return;
        }
        var cached = !refresh && requested.Subscription is { } source && store.LastUpdated(source) is not null;
        Status = cached ? "正在读取本地缓存…" : "正在加载订阅…";
        try
        {
            await Task.Run(() => session.LoadAsync(requested, cancellation, refresh), cancellation);
        }
        catch (PathDialException error)
        {
            var detail = HasNodes ? "已保留原有节点。" : "订阅已保存，可在设置中重试。";
            throw new PathDialException(error.Message + detail);
        }
        // Keep the UI aligned with the new kernel even if saving its selection fails.
        var previous = settings;
        settings = requested with { Node = session.Selected };
        Changed(nameof(Subscriptions));
        if (settings != previous) store.Save(settings);
        if (requested.Subscription != previous.Subscription)
        {
            Search = "";
            FavoritesOnly = HideFailed = false;
            nextRefreshCheck = default;
        }
        Status = $"{(cached ? "已从本地缓存加载" : "已加载")} {session.Nodes.Count} 个节点。";
        if (refresh && previous.Subscription == requested.Subscription && nodes.Length > 0)
        {
            var oldNames = nodes.Select(n => n.Name).ToHashSet();
            var newNames = session.Nodes.Select(n => n.Name).ToHashSet();
            var removed = oldNames.Except(newNames).ToHashSet();
            var affected = settings.ActiveApps.Count(a => a.RouteNode is { } route &&
                route.SubscriptionId == FavoriteScope && removed.Contains(route.NodeName));
            Status += $" 新增 {newNames.Except(oldNames).Count()}，移除 {removed.Count}。";
            if (affected > 0)
            {
                Status += $" {affected} 个应用的独立节点已移除。";
                TrayNotice?.Invoke("请检查应用线路", Status);
            }
        }
    }

    internal Task SetExecutableAsync(string path, bool mihomo) => ReconfigureAsync(mihomo
        ? settings with { Mihomo = path } : settings with { Proxifyre = path });

    private Task ReconfigureAsync(Settings updated) => RunAsync(async token =>
    {
        var modeChanged = Mode != updated.Mode;
        Persist(updated);
        if (modeChanged) await RefreshDiagnosticsAsync(token);
        linkOnline = demo || await Task.Run(() => platform.IsOnline(Egress), token);
        await session.ResetAsync(token);
        if (!demo && settings.Subscription is not null && settings.Mihomo.Length > 0 && LinkOnline)
            await LoadAsync(settings, token);
    });

    private async Task ToggleAsync(CancellationToken cancellation)
    {
        if (demo) { demoConnected = !demoConnected; return; }
        if (RestorePending)
        {
            Persist(settings with { ProxyActive = false });
            Status = "已取消自动恢复代理。";
            return;
        }
        if (IsActive)
        {
            Status = "正在断开代理…";
            await Task.Run(() => session.StopAsync(cancellation), cancellation);
            Persist(settings with { ProxyActive = false });
            Status = "代理已断开。";
        }
        else
        {
            Status = "正在开启代理…";
            await Task.Run(() => session.StartAsync(settings, cancellation), cancellation);
            Persist(settings with { Node = session.Selected, ProxyActive = true });
            Status = "代理已开启。";
        }
    }

    internal Task ChooseNodeAsync(NodeRow row) => RunAsync(async cancellation =>
    {
        if (row.GroupId is { } groupId)
        {
            await ChooseStrategyGroupCoreAsync(groupId, cancellation);
            return;
        }
        if (!demo) await session.SelectAsync(row.Name, cancellation);
        Persist(settings.WithActivePreset(p => p with { SelectedGroupId = "" }) with { Node = row.Name });
        Status = $"已选择 {row.Name}";
    });

    internal Task ChooseStrategyGroupAsync(StrategyGroupRow row) => RunAsync(async cancellation =>
        await ChooseStrategyGroupCoreAsync(row.Id, cancellation));

    private async Task ChooseStrategyGroupCoreAsync(string groupId, CancellationToken cancellation)
    {
        var group = settings.ActiveGroups.FirstOrDefault(g => g.Id == groupId)
            ?? throw new PathDialException("未找到该策略组。");
        if (!demo) await session.SelectGroupAsync(groupId, cancellation);
        Persist(settings.WithActivePreset(p => p with { SelectedGroupId = groupId }));
        Status = $"已切换到策略组「{group.Name}」";
    }

    internal IReadOnlyList<SubscriptionProfile> AllSubscriptionProfiles => settings.Profiles.ToArray();

    internal IReadOnlyList<Node> AllAvailableNodes => demo
        ? nodes.Select(r => r.Node).ToArray()
        : session.AllNodes;

    internal IReadOnlyList<(string PresetName, StrategyGroup Group)> OtherPresetGroups =>
        settings.EffectivePresets
            .Where(p => p.Id != settings.ActivePreset.Id)
            .SelectMany(p => p.Groups.Select(g => (p.Name, g)))
            .ToArray();

    internal IReadOnlyList<AppPreset> AllPresets => settings.EffectivePresets;

    internal string SubscriptionTitle(string subId)
    {
        var profile = settings.Profiles.FirstOrDefault(p => p.EffectiveId == subId);
        if (profile is null) return "未知订阅";
        if (profile.Name.Length > 0) return profile.Name;
        return !profile.Source.Remote ? Path.GetFileName(profile.Source.Value) :
            Subscription.TryWebUri(profile.Source.Value, out var uri) ? uri.Host : "远程订阅";
    }

    internal Task SaveStrategyGroupAsync(StrategyGroup? previous, StrategyGroup updated) => RunAsync(async token =>
    {
        var nextSettings = settings.WithActivePreset(preset =>
        {
            var list = preset.Groups.ToList();
            var idx = previous is null ? -1 : list.FindIndex(g => g.Id == previous.Id);
            if (idx >= 0) list[idx] = updated;
            else list.Add(updated);
            return preset with { Groups = list };
        });
        Persist(nextSettings);
        if (!demo && settings.Subscription is not null)
            await LoadAsync(nextSettings, token);
        Status = previous is null ? $"已创建策略组「{updated.Name}」。" : $"策略组「{updated.Name}」已更新。";
    }, tag: previous is null ? "group-add" : $"group:{previous.Id}");

    internal Task ImportStrategyGroupAsync(StrategyGroup source) => RunAsync(async token =>
    {
        var copy = source with { Id = Guid.NewGuid().ToString("N") };
        var existingNames = settings.ActiveGroups.Select(g => g.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (existingNames.Contains(copy.Name))
        {
            var baseName = copy.Name;
            for (var i = 2; ; i++)
            {
                var candidate = $"{baseName} ({i})";
                if (!existingNames.Contains(candidate)) { copy = copy with { Name = candidate }; break; }
            }
        }
        var nextSettings = settings.WithActivePreset(preset => preset with { Groups = [.. preset.Groups, copy] });
        Persist(nextSettings);
        if (!demo && settings.Subscription is not null)
            await LoadAsync(nextSettings, token);
        Status = $"已将策略组「{copy.Name}」复制到当前预设。";
    }, tag: "group-import");

    internal Task DeleteStrategyGroupAsync(StrategyGroupRow row) => RunAsync(async token =>
    {
        var nextSettings = settings.WithActivePreset(preset => preset with
        {
            Groups = preset.Groups.Where(g => g.Id != row.Id).ToArray(),
            SelectedGroupId = preset.SelectedGroupId == row.Id ? "" : preset.SelectedGroupId
        });
        Persist(nextSettings);
        if (!demo && settings.Subscription is not null)
            await LoadAsync(nextSettings, token);
        Status = $"已删除策略组「{row.Name}」。";
    }, tag: $"group-del:{row.Id}");

    internal Task SwitchPresetAsync(string presetId) => RunAsync(async token =>
    {
        if (presetId == settings.ActivePreset.Id) return;
        var next = settings.WithPresets(settings.EffectivePresets, presetId);
        Persist(next);
        SyncAppsCollection();
        if (!demo && settings.Subscription is not null)
            await LoadAsync(next, token);
        if (!demo && IsActive && Mode != EngineMode.Launch)
            await Task.Run(() => session.UpdateAppsAsync(next, token), token);
        Status = $"已切换到预设「{next.ActivePreset.Name}」。";
    });

    internal Task CreatePresetAsync(string name, bool copyCurrent, bool switchNow) => RunAsync(async token =>
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) throw new PathDialException("请输入预设名称。");
        var cur = settings.ActivePreset;
        var copies = cur.Groups.ToDictionary(g => g.Id, g => g with { Id = Guid.NewGuid().ToString("N") });
        var created = new AppPreset(
            Guid.NewGuid().ToString("N"),
            trimmed,
            copyCurrent ? cur.Apps.Select(app => copies.TryGetValue(app.RouteGroupId, out var group)
                ? app with { RouteGroupId = group.Id } : app).ToArray() : [],
            copyCurrent ? copies.Values.ToArray() : [],
            "");
        var list = settings.EffectivePresets.Append(created).ToArray();
        var targetId = switchNow ? created.Id : cur.Id;
        var next = settings.WithPresets(list, targetId);
        Persist(next);
        if (switchNow)
        {
            SyncAppsCollection();
            if (!demo && settings.Subscription is not null)
                await LoadAsync(next, token);
            if (!demo && IsActive && Mode != EngineMode.Launch)
                await Task.Run(() => session.UpdateAppsAsync(next, token), token);
        }
        Status = switchNow ? $"已创建并切换到预设「{trimmed}」。" : $"已创建预设「{trimmed}」。";
    });

    internal Task RenamePresetAsync(string presetId, string newName) => RunAsync(_ =>
    {
        var trimmed = newName.Trim();
        if (trimmed.Length == 0) throw new PathDialException("请输入预设名称。");
        var list = settings.EffectivePresets.Select(p => p.Id == presetId ? p with { Name = trimmed } : p).ToArray();
        Persist(settings.WithPresets(list, settings.ActivePreset.Id));
        Status = $"预设已重命名为「{trimmed}」。";
        return Task.CompletedTask;
    });

    internal Task DeletePresetAsync(string presetId) => RunAsync(async token =>
    {
        var currentList = settings.EffectivePresets;
        if (currentList.Count <= 1) throw new PathDialException("至少保留一个预设。");
        var remaining = currentList.Where(p => p.Id != presetId).ToArray();
        var switched = presetId == settings.ActivePreset.Id;
        var nextId = switched ? remaining[0].Id : settings.ActivePreset.Id;
        var next = settings.WithPresets(remaining, nextId);
        Persist(next);
        if (switched)
        {
            SyncAppsCollection();
            if (!demo && settings.Subscription is not null)
                await LoadAsync(next, token);
            if (!demo && IsActive && Mode != EngineMode.Launch)
                await Task.Run(() => session.UpdateAppsAsync(next, token), token);
        }
        Status = "预设已删除。";
    });

    private void SyncAppsCollection()
    {
        Apps.Clear();
        foreach (var app in settings.ActiveApps) Apps.Add(new(app, ToggleApp));
    }

    internal void ScheduleLatency(IEnumerable<NodeRow> visible, bool enabled)
    {
        var viewport = visible.Where(row => !row.IsGroup).ToArray();
        var current = DashboardVisible || viewport.Contains(SelectedRow) ? SelectedRow?.Node : null;
        scheduler.Schedule(current, viewport.Select(row => row.Node),
            enabled && !closing && !busy && !IsBlocked && LinkOnline && (DashboardVisible || NodesVisible));
    }

    private async Task TestAsync(bool all)
    {
        if (all) batchStop = new();
        Changed(nameof(BatchLabel));
        testing = true;
        testingTag = all ? "all" : "one";
        var target = all ? null : SelectedRow;
        if (target is not null) target.Testing = true;
        RefreshState();
        try
        {
            if (all) await scheduler.TestAllAsync(filteredNodes.Select(row => row.Node).ToArray(), batchStop!.Token);
            else if (target is not null) await scheduler.TestAsync(target.Node);
        }
        finally
        {
            if (target is not null) target.Testing = false;
            testing = false;
            batchStop?.Dispose();
            batchStop = null;
            Changed(nameof(BatchLabel));
            if (HideFailed || SortDelay) Filter();
            testingTag = null;
            RefreshState();
        }
    }

    internal async Task TestNodeAsync(NodeRow row)
    {
        if (!CanProbe || row.IsGroup || row.Testing) return;
        row.Testing = true;
        try { await scheduler.TestAsync(row.Node); }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception error) { if (!closing) Status = Message(error); }
        finally { row.Testing = false; }
    }

    private static async Task<int?> DemoProbeAsync(Node node, CancellationToken cancellation)
    {
        await Task.Delay(175, cancellation);
        var seed = (int)((uint)node.Name.GetHashCode(StringComparison.Ordinal) % 600);
        return seed % 11 == 0 ? null : 21 + seed % 425;
    }

    private void OnLatency(string name, LatencyReading reading)
    {
        _ = dispatcher.InvokeAsync(() =>
        {
            if (closing || scheduler.Get(name) != reading || !rows.TryGetValue(name, out var row)) return;
            var wasFailed = row.Failed;
            row.Record(reading);
            if (!testing && ((HideFailed && wasFailed != row.Failed) || SortDelay)) Filter();
            if (row == SelectedRow) Changed(nameof(CurrentDelay));
        });
    }

    internal void Poll()
    {
        if (closing || busy || ticking) return;
        if (SubnetRestorePending && !testing && DateTime.UtcNow >= nextSubnetRestore)
        {
            _ = RunAsync(RestoreSubnetAsync, subnetOperation: true, tag: "apply-subnet");
            return;
        }
        if (RestorePending && LinkOnline && !testing && DateTime.UtcNow >= nextRestore)
        {
            _ = RunAsync(RestoreProxyAsync, tag: "toggle");
            return;
        }
        if (!RestorePending && !demo && !testing && !IsBlocked && LinkOnline && settings.RefreshHours > 0 &&
            settings.Subscription is { Remote: true } source && DateTime.UtcNow >= nextRefreshCheck)
        {
            nextRefreshCheck = DateTime.UtcNow.AddMinutes(1);
            if (store.LastUpdated(source) is { } last &&
                DateTime.UtcNow - last.ToUniversalTime() >= TimeSpan.FromHours(settings.RefreshHours))
            {
                nextRefreshCheck = DateTime.UtcNow.AddMinutes(15);
                _ = RunAsync(token => LoadAsync(settings, token, refresh: true), tag: $"sub:{FavoriteScope}");
                return;
            }
        }
        tickTask = PollAsync();
    }

    private async Task PollAsync()
    {
        ticking = true;
        try
        {
            var previous = IsBlocked;
            var wasOnline = linkOnline;
            linkOnline = demo || await Task.Run(() => platform.IsOnline(Egress));
            if (!wasOnline && linkOnline) nextRestore = default;
            if (!demo && IsActive)
                await Task.Run(() => session.TickAsync(settings, lifetime.Token), lifetime.Token);
            if (!previous && IsBlocked)
            {
                Status = "固定出口或内核异常，代理已阻断。";
                if (NotifyDrop) TrayNotice?.Invoke("代理已阻断", Status);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        { if (!closing) Status = Message(error); }
        catch (OperationCanceledException) { }
        finally { ticking = false; if (!closing) RefreshState(poll: true); }
    }

    private Task RunAsync(Func<CancellationToken, Task> operation, bool subnetOperation = false, string? tag = null)
    {
        if (busy || closing) return Task.CompletedTask;
        busy = true;
        busyTag = tag;
        RefreshState();
        pending = RunOperationAsync(operation, subnetOperation);
        return pending;
    }

    private async Task RunOperationAsync(Func<CancellationToken, Task> operation, bool subnetOperation)
    {
        try
        {
            if (tickTask is not null) await tickTask;
            await operation(lifetime.Token);
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception error)
        {
            Status = Message(error);
            if (subnetOperation) SubnetStatus = Status;
        }
        finally
        {
            busy = false;
            busyTag = null;
            if (!closing)
            {
                UpdateNodes();
                RefreshState();
            }
        }
    }

    private static string Message(Exception error) => error switch
    {
        PathDialException => error.Message,
        UnauthorizedAccessException => "Windows 拒绝访问所需文件或网络资源。",
        IOException => "无法读取或写入所需文件，请检查占用和权限。",
        _ => $"操作失败（{error.GetType().Name}，0x{error.HResult:X8}）。"
    };

    private async Task RefreshAdaptersAsync(CancellationToken cancellation)
    {
        var values = demo ? new[] { new Adapter("WLAN", 1, true), new Adapter("以太网", 2, true) } :
            await WindowsPlatform.PhysicalAdaptersAsync(cancellation);
        SetAdapters(values);
    }

    private void SetAdapters(IEnumerable<Adapter> values)
    {
        var list = new List<Choice> { new("", "系统默认") };
        list.AddRange(values.Select(adapter => new Choice(adapter.Name, adapter.Name + (adapter.Online ? "" : " · 离线"))));
        if (Egress.Length > 0 && list.All(item => !string.Equals(item.Key, Egress, StringComparison.OrdinalIgnoreCase))) list.Add(new(Egress, Egress + " · 离线"));
        adapters = list;
        Changed(nameof(Adapters));
        Changed(nameof(SelectedAdapter));
    }

    private async Task RefreshDiagnosticsAsync(CancellationToken cancellation)
    {
        if (demo)
        {
            Diagnostics = "演示模式无需驱动。";
            autoStart = false;
            return;
        }
        var (text, startup) = await Task.Run(() => (WindowsPlatform.Diagnostics(Mode), AutoStart.Target()), cancellation);
        Diagnostics = text;
        autoStart = !string.IsNullOrEmpty(startup);
        AutoStartElsewhere = autoStart && !string.Equals(startup, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
    }

    internal Task SaveAppAsync(AppRow? edit, AppProfile? profile) => RunAsync(async cancellation =>
    {
        var nextApps = settings.ActiveApps.Where(app => edit is null ||
            !string.Equals(app.Path, edit.Path, StringComparison.OrdinalIgnoreCase)).ToList();
        if (profile is not null && nextApps.Any(app => string.Equals(app.Path, profile.Path, StringComparison.OrdinalIgnoreCase)))
            throw new PathDialException("该应用已在列表中。");
        if (profile is not null)
        {
            var index = edit is null ? -1 : Apps.IndexOf(edit);
            if (index < 0) nextApps.Add(profile);
            else nextApps.Insert(index, profile);
        }
        var updated = settings.WithActivePreset(p => p with { Apps = nextApps });
        if (!demo && IsActive) await Task.Run(() => session.UpdateAppsAsync(updated, cancellation), cancellation);
        try { Persist(updated); }
        catch
        {
            if (!demo && IsActive) await session.UpdateAppsAsync(settings, CancellationToken.None);
            throw;
        }
        if (edit is not null && profile is not null) edit.Set(profile);
        else if (edit is not null) Apps.Remove(edit);
        else if (profile is not null) Apps.Add(new(profile, ToggleApp));
        Status = profile is null ? "应用已移除。" : edit is null ? "已添加应用，打开开关即可启用代理。" :
            profile.Selected ? "已保存应用代理设置。" : "已保存应用设置，代理已关闭。";
    });

    private void ToggleApp(AppRow row, bool chosen)
    {
        _ = ToggleAsync();
        async Task ToggleAsync()
        {
            await SaveAppAsync(row, row.App with { Selected = chosen });
            row.Set(row.App);
        }
    }

    internal Task SaveRuleAsync(RuleRow? edit, SubnetRule? rule) => RunAsync(async token =>
    {
        var next = settings.SubnetRules.Where(item => edit is null || item.Id != edit.Rule.Id).ToList();
        if (rule is not null)
        {
            if (string.IsNullOrWhiteSpace(rule.Interface)) throw new PathDialException("请选择网卡。");
            rule = rule with { Subnet = SubnetRule.Normalize(rule.Subnet) };
            var index = edit is null ? -1 : Rules.IndexOf(edit);
            if (index < 0) next.Add(rule);
            else next.Insert(index, rule);
        }
        var hasEnabled = next.Any(item => item.Enabled);
        if (demo)
        {
            subnetApplied = hasEnabled;
            SubnetStatus = hasEnabled ? $"已应用 {next.Count(item => item.Enabled)} 条演示网段规则。" : "已关闭所有网段规则。";
        }
        else if (hasEnabled)
        {
            SubnetStatus = await subnets.ApplyAsync(next, token);
            subnetApplied = true;
        }
        else
        {
            await subnets.ClearAsync(token);
            subnetApplied = false;
            SubnetStatus = "已释放所有网段规则。";
        }
        Persist(settings with { SubnetRules = next, SubnetActive = hasEnabled });
        if (edit is not null && rule is not null) edit.Set(rule);
        else if (edit is not null) Rules.Remove(edit);
        else if (rule is not null) Rules.Add(new(rule, ToggleRule));
        Status = SubnetStatus;
    }, subnetOperation: true, tag: "apply-subnet");

    private void ToggleRule(RuleRow row, bool chosen)
    {
        _ = ToggleAsync();
        async Task ToggleAsync()
        {
            await SaveRuleAsync(row, row.Rule with { Enabled = chosen });
            row.Set(row.Rule);
        }
    }

    private void Persist(Settings value)
    {
        var profilesChanged = settings.Subscription != value.Subscription || settings.Node != value.Node ||
            settings.OtherSubscriptions != value.OtherSubscriptions || settings.SubscriptionName != value.SubscriptionName;
        if (!demo) store.Save(value);
        settings = value;
        if (profilesChanged)
        {
            Changed(nameof(Subscriptions));
            Changed(nameof(SubscriptionStatus));
        }
    }

    private void UpdateNodes()
    {
        if (demo || displayedGeneration == session.Generation) return;
        displayedGeneration = session.Generation;
        scheduler.Reset();
        rows.Clear();
        var scope = FavoriteScope;
        var favorites = settings.FavoriteNodes.Where(f => f.SubscriptionId == scope).Select(f => f.NodeName).ToHashSet();
        nodes = session.Nodes.Select(node => new NodeRow(node, compact: settings.CompactNodeNames) { Favorite = favorites.Contains(node.Name) }).ToArray();
        foreach (var row in nodes) rows.Add(row.Name, row);
        Changed(nameof(Nodes));
        Filter();
        SyncStrategyGroupRows();
        RebuildDropdownItems();
    }

    private void SyncStrategyGroupRows()
    {
        var activeId = ActiveGroupId;
        var groups = settings.ActiveGroups;
        var next = new StrategyGroupRow[groups.Count];
        for (var i = 0; i < groups.Count; i++)
        {
            var g = groups[i];
            var existing = strategyGroups.FirstOrDefault(r => r.Id == g.Id) ?? new StrategyGroupRow(g);
            var summary = FormatGroupSummary(g);
            existing.Update(g, g.Id == activeId, summary,
                busy && busyTag == $"group:{g.Id}",
                busy && busyTag == $"group-del:{g.Id}");
            next[i] = existing;
        }
        if (strategyGroups.SequenceEqual(next)) return;
        strategyGroups = next;
        Changed(nameof(StrategyGroups));
        Changed(nameof(HasStrategyGroups));
        Changed(nameof(HasOtherPresetGroups));
    }

    private string FormatGroupSummary(StrategyGroup group)
    {
        var baseInfo = $"{StrategyMode.Label(group.Mode)} · {group.Members.Count} 个节点";
        if (!demo && session.GroupStatuses.TryGetValue(group.Id, out var st) && st.ActiveNodeName.Length > 0)
        {
            var subTitle = SubscriptionTitle(st.ActiveSubscriptionId);
            var delayText = st.Delay is int ms ? $" · {ms} ms" : "";
            return $"{baseInfo} · 当前：{subTitle} / {Settings.FormatNodeName(st.ActiveNodeName, settings.CompactNodeNames)}{delayText}";
        }
        return baseInfo + (group.Members.Count == 0 ? " · 请添加节点" : " · 待探活");
    }

    private void RebuildDropdownItems()
    {
        var items = new List<NodeRow>();
        var activeGroupId = ActiveGroupId;
        foreach (var group in settings.ActiveGroups)
        {
            var sub = FormatGroupSummary(group);
            var row = new NodeRow(new Node(group.Name, StrategyMode.Label(group.Mode)), group.Id, sub)
            {
                Selected = group.Id == activeGroupId,
                Delay = !demo && session.GroupStatuses.TryGetValue(group.Id, out var st) && st.Delay is int ms
                    ? $"{ms} ms" : "策略组"
            };
            items.Add(row);
        }
        if (dropdownItems.Length == items.Count + nodes.Length &&
            (nodes.Length == 0 || dropdownItems[items.Count] == nodes[0]) &&
            items.Select((r, i) => (r.GroupId, r.Name, r.Protocol, r.Delay, r.Selected) ==
                (dropdownItems[i].GroupId, dropdownItems[i].Name, dropdownItems[i].Protocol, dropdownItems[i].Delay, dropdownItems[i].Selected)).All(equal => equal))
            return;
        items.AddRange(nodes);
        dropdownItems = items.ToArray();
        Changed(nameof(DropdownItems));
        Changed(nameof(SelectedDropdownRow));
    }

    private void Filter()
    {
        var term = search.Trim();
        var matches = nodes.Where(row => (!favoritesOnly || row.Favorite) && (!hideFailed || !row.Failed) &&
            (term.Length == 0 || row.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
             row.Protocol.Contains(term, StringComparison.OrdinalIgnoreCase)));
        if (sortDelay) matches = matches.OrderBy(row => row.LastReading?.Milliseconds ?? (row.Failed ? int.MaxValue : int.MaxValue - 1));
        var next = matches.ToArray();
        if (filteredNodes.SequenceEqual(next)) { Changed(nameof(NodeCount)); Changed(nameof(BatchLabel)); return; }
        filteredNodes = next;
        Changed(nameof(FilteredNodes));
        Changed(nameof(NodeCount));
        Changed(nameof(BatchLabel));
        ((Command)TestAllCommand).Refresh();
    }

    private void ShowSelected()
    {
        var selected = SelectedRow;
        if (selected != visualSelection)
        {
            if (visualSelection is not null) visualSelection.Selected = false;
            visualSelection = selected;
            if (selected is not null) selected.Selected = true;
        }
        Changed(nameof(SelectedRow)); Changed(nameof(SelectedDropdownRow));
        Changed(nameof(NodeLabel)); Changed(nameof(CurrentDelay));
    }

    private string? publishedProxy;
    private void SyncProxyLink()
    {
        if (demo) return;
        var current = session.ActiveProxyUrl;
        if (string.Equals(publishedProxy, current, StringComparison.Ordinal)) return;
        publishedProxy = current;
        ProxyLink.Publish(current);
    }

    private void UpdateTrafficSpeed()
    {
        if (demo)
        {
            if (downHistory[0] == 0)
            {
                long[] sampleDown = [420, 560, 490, 780, 920, 840, 1150, 1340, 1080, 1420, 1290, 1580, 1460, 1720, 1610, 1890, 1540, 1420, 1680, 1790, 1620, 1510, 1480, 1460];
                long[] sampleUp = [110, 140, 130, 190, 220, 210, 280, 310, 260, 340, 300, 370, 330, 410, 380, 440, 350, 310, 380, 420, 360, 320, 310, 290];
                Array.Copy(sampleDown, downHistory, downHistory.Length);
                Array.Copy(sampleUp, upHistory, upHistory.Length);
            }
            return;
        }
        var now = DateTime.UtcNow;
        var traffic = session.Traffic;
        if (!IsActive)
        {
            upSpeedBps = 0;
            downSpeedBps = 0;
            lastUpload = 0;
            lastDownload = 0;
            lastTrafficAt = now;
            downHistory[historyCursor] = 0;
            upHistory[historyCursor] = 0;
            historyCursor = (historyCursor + 1) % downHistory.Length;
            return;
        }
        var elapsed = (now - lastTrafficAt).TotalSeconds;
        if (lastTrafficAt != default && elapsed >= 0.3)
        {
            var du = Math.Max(0, traffic.Upload - lastUpload);
            var dd = Math.Max(0, traffic.Download - lastDownload);
            upSpeedBps = (long)(du / elapsed);
            downSpeedBps = (long)(dd / elapsed);
            downHistory[historyCursor] = downSpeedBps;
            upHistory[historyCursor] = upSpeedBps;
            historyCursor = (historyCursor + 1) % downHistory.Length;
        }
        lastUpload = traffic.Upload;
        lastDownload = traffic.Download;
        lastTrafficAt = now;
    }

    private System.Windows.Media.StreamGeometry BuildSparkline(long[] samples, double width, double height, bool closed)
    {
        if (demo && downHistory[0] == 0) UpdateTrafficSpeed();
        var curve = new System.Windows.Media.StreamGeometry();
        using var context = curve.Open();
        var previous = new System.Windows.Point();
        var n = samples.Length;
        long max = 1024;
        for (var i = 0; i < n; i++)
        {
            if (samples[i] > max) max = samples[i];
        }

        for (var i = 0; i < n; i++)
        {
            var idx = demo ? i : (historyCursor + i) % n;
            var x = width * i / (n - 1);
            var ratio = Math.Clamp((double)samples[idx] / max, 0, 1);
            var y = height - 4 - ratio * (height - 10);
            var current = new System.Windows.Point(x, y);
            if (i == 0) context.BeginFigure(current, closed, closed);
            else
            {
                // Horizontal tangents keep the curve within each pair of measured values.
                var mid = (previous.X + x) / 2;
                context.BezierTo(new(mid, previous.Y), new(mid, y), current, true, true);
            }
            previous = current;
        }
        if (closed)
        {
            context.LineTo(new(width, height), false, false);
            context.LineTo(new(0, height), false, false);
        }
        return curve;
    }

    internal static string FormatSpeed(long bps)
    {
        if (bps < 1024) return $"{bps} B/s";
        if (bps < 1024 * 1024) return $"{bps / 1024d:N1} KB/s";
        return $"{bps / (1024d * 1024):N1} MB/s";
    }

    private void RefreshState(bool poll = false)
    {
        UpdateTrafficSpeed();
        SyncProxyLink();
        SyncStrategyGroupRows();
        RebuildDropdownItems();
        foreach (var property in new[] { nameof(CanConfigure), nameof(CanManageSubscriptions), nameof(CanEditApps), nameof(AppHint),
            nameof(HasNoSubscriptions), nameof(PowerLabel), nameof(IsBlocked), nameof(Presets), nameof(CurrentPresetId),
            nameof(ActivePresetName), nameof(ActiveGroupId),
            nameof(IsActive), nameof(StateText), nameof(EngineMessage), nameof(Outlet), nameof(Mode), nameof(Egress), nameof(SelectedAdapter), nameof(CanProbe),
            nameof(HasNodes), nameof(NodeLabel), nameof(CurrentDelay), nameof(EmptyNodesMessage), nameof(SubscriptionStatus),
            nameof(MihomoPath), nameof(ProxiFyrePath), nameof(ProbeUrl),
            nameof(ConnectionCount), nameof(Upload), nameof(Download), nameof(UpSpeed), nameof(DownSpeed),
            nameof(DownSparklinePoints), nameof(DownSparklineArea), nameof(UpSparklinePoints),
            nameof(Theme), nameof(IsThemeGraphite), nameof(IsThemeObsidian), nameof(IsThemeLight),
            nameof(AutoRecover), nameof(NotifyDrop),
            nameof(MinimizeToTray), nameof(CompactNodeNames), nameof(AutoStartEnabled), nameof(AutoStartElsewhere), nameof(CanToggleAutoStart),
            nameof(IsToggling), nameof(IsRecovering), nameof(IsTestingOne), nameof(IsTestingAll),
            nameof(IsApplyingSubnet), nameof(IsClearingSubnet), nameof(IsRefreshingAdapters), nameof(IsCheckingDiagnostics),
            nameof(IsAddingSubscription), nameof(IsImportingSubscription), nameof(IsSavingGroup), nameof(IsImportingGroup) }) Changed(property);
        if (!poll) Changed(nameof(Subscriptions));
        ShowSelected();
        foreach (var row in Apps)
        {
            var count = session.EngineStatus.Counts.GetValueOrDefault(row.Path);
            var state = !row.Chosen ? "代理已关闭" : IsBlocked ? "已阻断" : !IsActive ? "已开启 · 等待连接" :
                count == 0 ? "待命 · 0 个进程" : $"已接管 · {count} 个进程";
            var route = "跟随全局";
            if (row.App.RouteGroupId.Length > 0)
            {
                var group = settings.ActiveGroups.FirstOrDefault(g => g.Id == row.App.RouteGroupId);
                route = group == null ? "策略组已移除" : $"策略组 · {group.Name}";
                if (group == null || (!demo && HasNodes && !session.GroupStatuses.ContainsKey(group.Id)))
                    route += "（不可用，已阻断该线路）";
            }
            else if (row.App.RouteNode is { } target)
            {
                route = $"{SubscriptionTitle(target.SubscriptionId)} / {target.NodeName}";
                if (HasNodes && !AllAvailableNodes.Any(n => n.SubscriptionId == target.SubscriptionId && n.Name == target.NodeName))
                    route += "（不可用，已阻断该线路）";
            }
            var extraText = row.App.ExtraPaths.Count > 0 ? $"  ·  含 {row.App.ExtraPaths.Count} 个关联程序" : "";
            row.Status = $"{state}{extraText}  ·  {(row.App.RuleMode ? "规则代理" : "全局代理")}  ·  {route}";
        }
        FilterApps();
        foreach (var command in commands) command.Refresh();
    }

    internal Task<IReadOnlyList<ActiveConnection>> ConnectionsAsync() => session.ConnectionsAsync(lifetime.Token);

    internal static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024d:N1} KiB";
        if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024d * 1024):N1} MiB";
        return $"{bytes / (1024d * 1024 * 1024):N1} GiB";
    }

    public async ValueTask DisposeAsync()
    {
        if (closing) return;
        closing = true;
        await lifetime.CancelAsync();
        scheduler.Dispose();
        if (pending is not null) await pending;
        if (tickTask is not null) await tickTask;
        if (!demo) ProxyLink.Publish(null);
        try { await session.DisposeAsync(); }
        finally { await subnets.DisposeAsync(); lifetime.Dispose(); }
    }
}
