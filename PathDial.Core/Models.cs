using System.Security.Cryptography;
using System.Text;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Serialization;

namespace PathDial.Core;

public sealed record Subscription(string Value, bool Remote)
{
    public string StableId()
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes((Remote ? "r:" : "f:") + Value));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }

    public static bool TryWebUri(string source, out Uri address)
    {
        if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
            uri.Host.Length > 0 && uri.UserInfo.Length == 0)
        {
            address = uri;
            return true;
        }
        address = null!;
        return false;
    }
}
public sealed record SubscriptionUsage(long Upload, long Download, long Total, long Expire)
{
    public long Used => Math.Max(0, Upload) + Math.Max(0, Download);
    public long Remaining => Total > 0 ? Math.Max(0, Total - Used) : 0;

    public static SubscriptionUsage? Parse(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return null;
        long upload = -1, download = -1, total = -1, expire = -1;
        foreach (var part in header.Split(';'))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var key = part[..eq].Trim().ToLowerInvariant();
            var raw = part[(eq + 1)..].Trim();
            if (!double.TryParse(raw, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsed) || parsed < 0) continue;
            var value = (long)parsed;
            switch (key)
            {
                case "upload": upload = value; break;
                case "download": download = value; break;
                case "total": total = value; break;
                case "expire": expire = value; break;
            }
        }
        if (upload < 0 && download < 0 && total < 0 && expire < 0) return null;
        return new(Math.Max(0, upload), Math.Max(0, download), Math.Max(0, total), Math.Max(0, expire));
    }

    public string Summary()
    {
        var parts = new List<string>();
        if (Total > 0)
        {
            parts.Add(Used >= Total ? "流量已用尽" : $"剩余 {FormatSize(Remaining)}");
            parts.Add($"已用 {FormatSize(Used)} / {FormatSize(Total)}");
        }
        else if (Used > 0)
        {
            parts.Add($"已用 {FormatSize(Used)}");
        }
        if (Expire > 0)
        {
            var date = DateTimeOffset.FromUnixTimeSeconds(Expire).ToLocalTime();
            parts.Add((date < DateTimeOffset.Now ? "已过期 " : "到期 ") + date.ToString("yyyy-MM-dd"));
        }
        return string.Join(" · ", parts);
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024L * 1024) return $"{bytes / 1024d:N1} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024d * 1024):N1} MB";
        return $"{bytes / (1024d * 1024 * 1024):N2} GB";
    }
}

public sealed record SubscriptionProfile(Subscription Source, string Name = "", string Node = "", string Id = "")
{
    [JsonIgnore]
    public string EffectiveId => string.IsNullOrWhiteSpace(Id) ? Source.StableId() : Id;
}

public sealed record StrategyMember(string SubscriptionId, string NodeName);

public static class StrategyMode
{
    public const string Fallback = "fallback";
    public const string UrlTest = "url-test";
    public static bool Known(string mode) => mode is Fallback or UrlTest;
    public static string Label(string mode) => mode == UrlTest ? "自动测速" : "故障转移";
}

public sealed record StrategyGroup(
    string Id,
    string Name,
    string Mode = StrategyMode.Fallback,
    IReadOnlyList<StrategyMember>? Members = null,
    int Interval = 60,
    int Tolerance = 150)
{
    public IReadOnlyList<StrategyMember> Members { get; init; } = Members ?? [];
    [JsonIgnore]
    public string WireName => "grp_" + Id;
}

public sealed record AppPreset(
    string Id,
    string Name,
    IReadOnlyList<AppProfile>? Apps = null,
    IReadOnlyList<StrategyGroup>? Groups = null,
    string SelectedGroupId = "")
{
    public IReadOnlyList<AppProfile> Apps { get; init; } = Apps ?? [];
    public IReadOnlyList<StrategyGroup> Groups { get; init; } = Groups ?? [];
}

public sealed record AppProfile(string Name, string Path, string Directory = "", string Arguments = "",
    string Method = "auto", bool Selected = true, bool MatchFolder = false, bool Chromium = false,
    string RouteGroupId = "", StrategyMember? RouteNode = null, bool RuleMode = false,
    IReadOnlyList<string>? ExtraPaths = null)
{
    public IReadOnlyList<string> ExtraPaths { get; init; } = ExtraPaths ?? [];
    [JsonIgnore]
    public bool HasRoute => RuleMode || RouteGroupId.Length > 0 || RouteNode is not null;
}
public sealed record SubnetRule(string Id, string Name, string Subnet, string Interface,
    string Mode = SubnetRule.Pin, bool Enabled = true)
{
    public const string Restrict = "nic_only_subnet";
    public const string Pin = "subnet_only_nic";

    public static string Normalize(string input)
    {
        var parts = input.Trim().Split('/');
        if (!IPAddress.TryParse(parts[0], out var address) || parts.Length > 2 || parts[0].Contains('%') ||
            address.AddressFamily == AddressFamily.InterNetwork && !ValidIpv4(parts[0]))
            throw new PathDialException("请输入有效的 IPv4 或 IPv6 网段。");
        var bytes = address.GetAddressBytes();
        var bits = bytes.Length * 8;
        if (parts.Length == 2 && (!int.TryParse(parts[1], out bits) || bits < 1 || bits > bytes.Length * 8))
            throw new PathDialException("网段前缀长度无效。请指定比默认路由更具体的网段。");
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] &= (byte)(255 << (8 - Math.Clamp(bits - 8 * i, 0, 8)));
        return $"{new IPAddress(bytes)}/{bits}";
    }

    private static bool ValidIpv4(string address)
    {
        var octets = address.Split('.');
        return octets.Length == 4 && octets.All(octet => octet.Length is >= 1 and <= 3 &&
            (octet.Length == 1 || octet[0] != '0') && octet.All(char.IsAsciiDigit));
    }
}

public sealed record Settings
{
    public static IReadOnlyList<string> ProbeUrls { get; } =
    [
        "https://cp.cloudflare.com/generate_204",
        "https://www.gstatic.com/generate_204",
        "https://www.google.com/generate_204"
    ];
    public string ProbeUrl { get; init; } = ProbeUrls[0];
    public string Mihomo { get; init; } = "";
    public string Proxifyre { get; init; } = "";
    public Subscription? Subscription { get; init; }
    public int RefreshHours { get; init; }
    public IReadOnlyList<StrategyMember> FavoriteNodes { get; init; } = [];
    public string SubscriptionName { get; init; } = "";
    public string SubscriptionId { get; init; } = "";
    [JsonIgnore]
    public IReadOnlyList<SubscriptionProfile> OtherSubscriptions { get; init; } = [];
    [JsonIgnore]
    public IEnumerable<SubscriptionProfile> Profiles => Subscription is null ? OtherSubscriptions :
        OtherSubscriptions.Prepend(new(Subscription, SubscriptionName, Node, SubscriptionId));

    public Settings WithProfiles(IEnumerable<SubscriptionProfile> profiles)
    {
        var ordered = profiles.DistinctBy(profile => profile.Source).ToArray();
        var current = ordered.FirstOrDefault();
        return this with
        {
            FavoriteNodes = FavoriteNodes.Where(f => ordered.Any(p => p.EffectiveId == f.SubscriptionId)).ToArray(),
            Subscription = current?.Source, SubscriptionName = current?.Name ?? "",
            SubscriptionId = current?.Id ?? "",
            Node = current?.Node ?? "", OtherSubscriptions = ordered.Skip(1).ToArray()
        };
    }

    public string Node { get; init; } = "";
    public string Egress { get; init; } = "";
    public string Mode { get; init; } = EngineMode.ProxiFyre;
    public bool AutoRecoverEgress { get; init; }
    public bool NotifyEgressDrop { get; init; } = true;
    public bool MinimizeToTray { get; init; } = true;
    public bool CompactNodeNames { get; init; }
    public string Theme { get; init; } = "graphite";
    public bool ProxyActive { get; init; }

    public static string FormatNodeName(string raw, bool compact)
    {
        if (string.IsNullOrEmpty(raw) || !compact) return raw ?? "";
        var text = raw.Trim();
        if (text.Length == 0) return raw;
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s*[\(\[（【\{][^\)\]）】\}]*[\)\]）】\}]", "");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"\s*(?:[|｜·•/]|(?:\s[-—–_]+\s)).*$", "");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"(?:\s+|(?<=\d))(?:推荐|优选|高速|低延迟|稳定|解锁|原生|家宽|专线|直连|中转|备用|免费|VIP|Pro|Plus|IPLC|IEPL|BGP|CN2|GIA|\d+(?:\.\d+)?[xX倍]|[xX]\d+(?:\.\d+)?).*$", "");
        text = text.Trim();
        return text.Length == 0 ? raw : text;
    }
    public bool SubnetActive { get; init; }
    public IReadOnlyList<AppProfile> Apps { get; init; } = [];
    public IReadOnlyList<AppPreset> Presets { get; init; } = [];
    public string CurrentPresetId { get; init; } = "default";
    public IReadOnlyList<SubnetRule> SubnetRules { get; init; } = [];

    [JsonIgnore]
    public IReadOnlyList<AppPreset> EffectivePresets => Presets.Count > 0
        ? Presets
        : [new AppPreset("default", "默认", Apps)];

    [JsonIgnore]
    public AppPreset ActivePreset => EffectivePresets.FirstOrDefault(preset => preset.Id == CurrentPresetId)
        ?? EffectivePresets[0];

    [JsonIgnore]
    public IReadOnlyList<AppProfile> ActiveApps => Presets.Count > 0 ? ActivePreset.Apps : Apps;

    [JsonIgnore]
    public IReadOnlyList<StrategyGroup> ActiveGroups => ActivePreset.Groups;

    [JsonIgnore]
    public string ActiveGroupId => ActivePreset.SelectedGroupId;

    [JsonIgnore]
    public StrategyGroup? ActiveGroup => ActiveGroups.FirstOrDefault(group => group.Id == ActiveGroupId);

    public Settings WithPresets(IEnumerable<AppPreset> presets, string currentPresetId)
    {
        var list = presets.ToArray();
        if (list.Length == 0) list = [new AppPreset("default", "默认", Apps)];
        var active = list.FirstOrDefault(preset => preset.Id == currentPresetId) ?? list[0];
        return this with { Presets = list, CurrentPresetId = active.Id, Apps = active.Apps };
    }

    public Settings WithActivePreset(Func<AppPreset, AppPreset> transform)
    {
        var list = EffectivePresets;
        var active = ActivePreset;
        var updated = transform(active);
        var next = list.Select(preset => preset.Id == active.Id ? updated : preset).ToArray();
        return this with { Presets = next, CurrentPresetId = updated.Id, Apps = updated.Apps };
    }
}

public static class EngineMode
{
    public const string ProxiFyre = "proxifyre";
    public const string Launch = "launch";
    public static bool Known(string mode) => mode is ProxiFyre or Launch;
}

public sealed class PathDialException(string message) : Exception(message);
public sealed record Node(string Name, string Protocol, string? Provider = null,
    string SubscriptionId = "", string InternalName = "")
{
    public string WireName => InternalName.Length > 0 ? InternalName : Name;
}
public sealed record GroupStatus(string GroupId, string ActiveSubscriptionId, string ActiveNodeName, int? Delay);
public sealed record ActiveConnection(string Application, string Destination, string Network, string Node, long Upload, long Download);
public sealed record Traffic(int Count = 0, long Upload = 0, long Download = 0);
public sealed record EngineStatus(IReadOnlyDictionary<string, int> Counts, string Message = "");
public enum SessionState { Disconnected, Connected, Blocked, Faulted }

public interface IKernel : IAsyncDisposable
{
    IReadOnlyList<Node> Nodes { get; }
    IReadOnlyList<Node> AllNodes => Nodes;
    IReadOnlyDictionary<string, GroupStatus> GroupStatuses => new Dictionary<string, GroupStatus>();
    bool SupportsHotReload => false;
    bool Alive { get; }
    string? ProxyUrl => null;
    Task SelectAsync(string node, bool resetConnections, CancellationToken cancellation);
    Task<IReadOnlyList<ActiveConnection>> ConnectionsAsync(CancellationToken cancellation) =>
        Task.FromResult<IReadOnlyList<ActiveConnection>>([]);
    Task<Traffic> TrafficAsync(CancellationToken cancellation);
    Task<int?> ProbeAsync(Node node, CancellationToken cancellation);
    Task ReloadAsync(Settings settings, CancellationToken cancellation, bool refresh = false) =>
        throw new NotSupportedException();
    Task<IReadOnlyDictionary<string, GroupStatus>> RefreshGroupsAsync(CancellationToken cancellation) =>
        Task.FromResult<IReadOnlyDictionary<string, GroupStatus>>(new Dictionary<string, GroupStatus>());
    Task ResetConnectionsAsync(CancellationToken cancellation) => Task.CompletedTask;
}

public interface ITakeover : IAsyncDisposable
{
    Task<EngineStatus> UpdateAsync(IReadOnlyList<AppProfile> apps, CancellationToken cancellation);
    Task<EngineStatus> UpdateProfilesAsync(IReadOnlyList<AppProfile> profiles, CancellationToken cancellation) =>
        UpdateAsync(profiles.Where(a => a.Selected).ToArray(), cancellation);
}

public interface ISessionPlatform
{
    bool IsOnline(string adapter);
    ValueTask<IAsyncDisposable> AcquireAsync(string mode, CancellationToken cancellation);
    Task<IKernel> LoadAsync(Settings settings, CancellationToken cancellation, bool refresh = false);
    Task<ITakeover> StartAsync(Settings settings, IKernel kernel, CancellationToken cancellation);
}
