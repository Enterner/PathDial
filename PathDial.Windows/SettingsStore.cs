using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PathDial.Core;

namespace PathDial.Windows;

public sealed record SettingsResult(Settings Settings, bool Imported, bool SubscriptionNeedsEntry);

public sealed class SettingsStore(string? localAppData = null)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true
    };
    private readonly string data = localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public string CurrentFile => Path.Combine(data, "PathDial", "app-settings.json");
    internal SubscriptionCache Cache => new(Path.GetDirectoryName(CurrentFile)!);

    public void RemoveCache(Subscription source) => Cache.Remove(source);
    public DateTime? LastUpdated(Subscription source) => source.Remote ? Cache.Updated(source) : null;
    public SubscriptionUsage? Usage(Subscription source) => source.Remote ? Cache.Usage(source) : null;
    public async Task<bool> PrefetchAsync(Subscription source, CancellationToken cancellation)
    {
        if (!source.Remote) return false;
        var fetched = await Subscriptions.FetchAsync(source, null, cancellation);
        Cache.Save(source, new(fetched.Content, new(), fetched.Usage));
        return true;
    }
    public string? LegacyFile
    {
        get
        {
            var directory = Path.Combine(data, "VPNPlusPlus");
            return new[] { "app-settings.json", "settings.json" }
                .Select(name => Path.Combine(directory, name)).FirstOrDefault(File.Exists);
        }
    }

    public SettingsResult Load(bool import)
    {
        var currentExists = File.Exists(CurrentFile);
        var path = currentExists ? CurrentFile : import ? LegacyFile : null;
        if (path is null)
        {
            var defaults = new Settings();
            Save(defaults);
            return new(defaults, false, false);
        }
        JsonObject document;
        try
        {
            document = JsonNode.Parse(File.ReadAllText(path)) as JsonObject ??
                throw new JsonException();
        }
        catch (JsonException) { throw new PathDialException("配置文件格式无效。"); }

        var needsEntry = false;
        var profiles = new List<SubscriptionProfile>();
        foreach (var entry in Entries(document, "other_subscriptions").Prepend(document))
        {
            if (entry["subscription"] is not JsonObject source) continue;
            var remote = Bool(source, "remote");
            var value = String(source, "value");
            if (remote)
            {
                try
                {
                    var raw = Convert.FromBase64String(String(entry, "subscription_dpapi"));
                    var bytes = ProtectedData.Unprotect(raw, null, DataProtectionScope.CurrentUser);
                    value = new UTF8Encoding(false, true).GetString(bytes);
                }
                catch (Exception error) when (error is CryptographicException or ArgumentException or FormatException)
                {
                    needsEntry = true;
                    continue;
                }
            }
            if (value.Length > 0)
                profiles.Add(new(new(value, remote), String(entry, "subscription_name"), String(entry, "node"),
                    String(entry, "subscription_id")));
        }

        var mode = String(document, "mode");
        var legacyApps = ReadApps(document, "apps");
        var presets = Entries(document, "presets").Select(ReadPreset).OfType<AppPreset>().ToArray();
        var currentPresetId = String(document, "current_preset_id");
        if (presets.Length > 0 && !presets.Any(preset => preset.Id == currentPresetId))
            currentPresetId = presets[0].Id;
        var settings = new Settings
        {
            RefreshHours = Int(document, "refresh_hours", 0) switch { 6 => 6, 12 => 12, 24 => 24, _ => 0 },
            FavoriteNodes = Entries(document, "favorite_nodes")
                .Select(m => new StrategyMember(String(m, "subscription_id"), String(m, "node_name")))
                .Where(m => m.SubscriptionId.Length > 0 && m.NodeName.Length > 0).Distinct().ToArray(),
            Mihomo = String(document, "mihomo"),
            ProbeUrl = Settings.ProbeUrls.FirstOrDefault(url => url == String(document, "probe_url")) ?? Settings.ProbeUrls[0],
            Proxifyre = String(document, "proxifyre"),
            Node = String(document, "node"),
            Egress = String(document, "egress"),
            Mode = EngineMode.Known(mode) ? mode : EngineMode.ProxiFyre,
            AutoRecoverEgress = Bool(document, "auto_recover_egress"),
            NotifyEgressDrop = Bool(document, "notify_egress_drop", true),
            MinimizeToTray = Bool(document, "minimize_to_tray", true),
            CompactNodeNames = Bool(document, "compact_node_names"),
            Theme = String(document, "theme") is { Length: > 0 } savedTheme ? savedTheme : "graphite",
            ProxyActive = Bool(document, "proxy_active"),
            SubnetActive = Bool(document, "subnet_active"),
            Apps = presets.Length > 0 ? presets.First(p => p.Id == currentPresetId).Apps : legacyApps,
            Presets = presets,
            CurrentPresetId = currentPresetId.Length > 0 ? currentPresetId : "default",
            SubnetRules = Entries(document, "subnet_rules").Select(ReadRule).OfType<SubnetRule>().ToArray()
        };
        if (profiles.Count > 0) settings = settings.WithProfiles(profiles);
        if (!currentExists) Save(settings);
        return new(settings, !currentExists, needsEntry);
    }

    public void Save(Settings settings)
    {
        var document = JsonSerializer.SerializeToNode(settings, Json)!.AsObject();
        if (settings.Subscription is { } source) WriteSource(document, source);
        var others = new JsonArray();
        foreach (var profile in settings.OtherSubscriptions)
        {
            var entry = new JsonObject
            {
                ["subscription_name"] = profile.Name,
                ["subscription_id"] = profile.Id,
                ["node"] = profile.Node
            };
            WriteSource(entry, profile.Source);
            others.Add(entry);
        }
        document["other_subscriptions"] = others;
        AtomicFile.Write(CurrentFile, Encoding.UTF8.GetBytes(document.ToJsonString(Json)));
    }

    private static void WriteSource(JsonObject document, Subscription source)
    {
        if (source.Remote)
        {
            var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(source.Value), null,
                DataProtectionScope.CurrentUser);
            document["subscription"] = new JsonObject { ["remote"] = true };
            document["subscription_dpapi"] = Convert.ToBase64String(encrypted);
        }
        else document["subscription"] = JsonSerializer.SerializeToNode(source, Json);
    }

    private static IEnumerable<JsonObject> Entries(JsonObject document, string key) =>
        document[key] is JsonArray list ? list.OfType<JsonObject>() : [];

    private static string String(JsonObject? document, string key) =>
        document?[key] is JsonValue value && value.TryGetValue<string>(out var result) ? result : "";

    private static bool Bool(JsonObject? objectNode, string key, bool fallback = false) =>
        objectNode?[key] is JsonValue value && value.TryGetValue<bool>(out var result) ? result : fallback;

    private static int Int(JsonObject? objectNode, string key, int fallback) =>
        objectNode?[key] is JsonValue value && value.TryGetValue<int>(out var result) ? result : fallback;

    private static AppProfile[] ReadApps(JsonObject parent, string key) =>
        Entries(parent, key).Select(app => new AppProfile(String(app, "name"), String(app, "path"),
            String(app, "directory"), String(app, "arguments"), String(app, "method") is "env" or "chromium" ?
            String(app, "method") : "auto", Bool(app, "selected", true),
            Bool(app, "match_folder"), Bool(app, "chromium"), String(app, "route_group_id"),
            app["route_node"] is JsonObject node ? new StrategyMember(String(node, "subscription_id"), String(node, "node_name")) : null))
            .Where(app => app.Path.Length > 0).DistinctBy(app => app.Path, StringComparer.OrdinalIgnoreCase).ToArray();

    private static AppPreset? ReadPreset(JsonObject item)
    {
        var id = String(item, "id");
        var name = String(item, "name");
        if (name.Length == 0) return null;
        var groups = Entries(item, "groups").Select(ReadGroup).OfType<StrategyGroup>().ToArray();
        var selectedGroup = String(item, "selected_group_id");
        if (selectedGroup.Length > 0 && !groups.Any(g => g.Id == selectedGroup)) selectedGroup = "";
        return new(id.Length > 0 ? id : Guid.NewGuid().ToString("N"), name, ReadApps(item, "apps"), groups, selectedGroup);
    }

    private static StrategyGroup? ReadGroup(JsonObject item)
    {
        var id = String(item, "id");
        var name = String(item, "name");
        if (name.Length == 0) return null;
        var mode = String(item, "mode");
        var members = Entries(item, "members")
            .Select(m => new StrategyMember(String(m, "subscription_id"), String(m, "node_name")))
            .Where(m => m.SubscriptionId.Length > 0 && m.NodeName.Length > 0)
            .Distinct()
            .ToArray();
        var interval = Math.Clamp(Int(item, "interval", 60), 15, 600);
        var tolerance = Math.Clamp(Int(item, "tolerance", 150), 0, 2000);
        return new(id.Length > 0 ? id : Guid.NewGuid().ToString("N"), name,
            StrategyMode.Known(mode) ? mode : StrategyMode.Fallback, members, interval, tolerance);
    }

    private static SubnetRule? ReadRule(JsonObject rule)
    {
        var id = String(rule, "id");
        var adapter = String(rule, "interface");
        var mode = String(rule, "mode");
        if (adapter.Length == 0 || mode is not ("" or SubnetRule.Pin or SubnetRule.Restrict)) return null;
        try
        {
            return new(id.Length == 0 ? Guid.NewGuid().ToString("N") : id, String(rule, "name"),
                SubnetRule.Normalize(String(rule, "subnet")), adapter,
                mode == SubnetRule.Restrict ? mode : SubnetRule.Pin, Bool(rule, "enabled", true));
        }
        catch (PathDialException) { return null; }
    }
}

internal static class AtomicFile
{
    public static void Write(string destination, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(data);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
