using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PathDial.Core;
using PathDial.Windows;

namespace PathDial.Tests;

public sealed class WindowsTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("pathdial-tests-").FullName;

    [Fact]
    public void FavoritesFollowSubscriptionAcrossSwitchAndRemoval()
    {
        var store = new SettingsStore(root);
        var a = new SubscriptionProfile(new("a.yaml", false));
        var b = new SubscriptionProfile(new("b.yaml", false), Id: "second");
        var settings = new Settings().WithProfiles([a, b]) with
        {
            RefreshHours = 12,
            FavoriteNodes = [new(a.EffectiveId, "same"), new(b.EffectiveId, "same")]
        };
        store.Save(settings.WithProfiles([b, a]));
        var loaded = store.Load(false).Settings;
        Assert.Equal(12, loaded.RefreshHours);
        Assert.Equal(settings.FavoriteNodes, loaded.FavoriteNodes);
        Assert.Equal(new StrategyMember("second", "same"), Assert.Single(loaded.WithProfiles([b]).FavoriteNodes));
        Assert.Empty(loaded.WithProfiles([]).FavoriteNodes);
    }

    [Fact]
    public void SwitchingProfilesKeepsNamesAndLastNodesAndProtectsEveryRemoteAddress()
    {
        var store = new SettingsStore(root);
        var a = new SubscriptionProfile(new("https://example.invalid/?token=first", true), "A", "A1");
        var b = new SubscriptionProfile(new("https://example.invalid/?token=second", true), "B", "B2");
        var local = new SubscriptionProfile(new(Path.Combine(root, "local.yaml"), false), "本地");
        store.Save(new Settings().WithProfiles([a, b, local]));
        Assert.DoesNotContain("token=", File.ReadAllText(store.CurrentFile));
        var settings = store.Load(false).Settings;
        Assert.Equal(new[] { a, b, local }, settings.Profiles);
        store.Save(settings.WithProfiles(settings.Profiles.Prepend(b)) with { Node = "B3" });
        var switched = store.Load(false).Settings;
        Assert.Equal(b.Source, switched.Subscription);
        Assert.Equal(new[] { b with { Node = "B3" }, a, local }, switched.Profiles);
        Assert.DoesNotContain("token=", File.ReadAllText(store.CurrentFile));
        store.Save(switched.WithProfiles([]));
        Assert.Empty(store.Load(false).Settings.Profiles);
    }

    [Fact]
    public void CacheIsEncryptedAndScopedToTheFullAddress()
    {
        var store = new SettingsStore(root);
        var source = new Subscription("https://example.invalid/?token=first", true);
        var second = new Subscription("https://example.invalid/?token=second", true);
        var content = "example-sensitive-content"u8.ToArray();
        store.Cache.Save(source, new(content, new()));
        Assert.Equal(content, store.Cache.Read(source)!.Content);
        Assert.Null(store.Cache.Read(second));
        var file = Assert.Single(Directory.GetFiles(Path.Combine(root, "PathDial", "subscriptions")));
        Assert.DoesNotContain("example-sensitive-content", Encoding.UTF8.GetString(File.ReadAllBytes(file)));
        File.WriteAllText(file, "damaged");
        Assert.Null(store.Cache.Read(source));
        store.RemoveCache(source);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void ImportsLegacyDpapiOnceAndKeepsOldFileUntouched()
    {
        var oldDir = Directory.CreateDirectory(Path.Combine(root, "VPNPlusPlus")).FullName;
        var oldPath = Path.Combine(oldDir, "settings.json");
        const string url = "https://example.invalid/subscription?token=fixture";
        var dpapi = ProtectedData.Protect(Encoding.UTF8.GetBytes(url), null, DataProtectionScope.CurrentUser);
        var text = JsonSerializer.Serialize(new
        {
            subscription = new { remote = true }, subscription_dpapi = Convert.ToBase64String(dpapi),
            node = "测试节点", mode = "wfp", egress = "TEST", minimize_to_tray = false,
            apps = new[] { new { name = "app", path = @"C:\tests\app.exe", selected = false, match_folder = true } },
            subnet_rules = new[] { new { id = "s", subnet = "10.2.3.4/16", @interface = "TEST", enabled = true } }
        });
        File.WriteAllText(oldPath, text);
        var store = new SettingsStore(root);
        var result = store.Load(true);
        Assert.True(result.Imported);
        Assert.False(result.SubscriptionNeedsEntry);
        Assert.Equal(new Subscription(url, true), result.Settings.Subscription);
        Assert.Equal(EngineMode.ProxiFyre, result.Settings.Mode);
        Assert.Equal("10.2.0.0/16", Assert.Single(result.Settings.SubnetRules).Subnet);
        Assert.True(Assert.Single(result.Settings.Apps).MatchFolder);
        Assert.False(Assert.Single(result.Settings.Apps).Selected);
        Assert.DoesNotContain("token=fixture", File.ReadAllText(store.CurrentFile));
        Assert.Equal(text, File.ReadAllText(oldPath));
        File.WriteAllText(oldPath, "{}");
        Assert.False(store.Load(true).Imported);
        Assert.Equal(new Subscription(url, true), store.Load(true).Settings.Subscription);
    }

    [Fact]
    public void LoadsPriorPathDialWfpSettingsWithDefaultEngine()
    {
        var store = new SettingsStore(root);
        Directory.CreateDirectory(Path.GetDirectoryName(store.CurrentFile)!);
        File.WriteAllText(store.CurrentFile, """{"mode":"wfp","node":"saved"}""");

        var result = store.Load(false);

        Assert.False(result.Imported);
        Assert.Equal(EngineMode.ProxiFyre, result.Settings.Mode);
        Assert.Equal("saved", result.Settings.Node);
    }

    [Fact]
    public void BadDpapiPreservesOtherSettingsAndPreferredFile()
    {
        var legacy = Directory.CreateDirectory(Path.Combine(root, "VPNPlusPlus")).FullName;
        File.WriteAllText(Path.Combine(legacy, "app-settings.json"),
            """{"subscription":{"remote":true},"subscription_dpapi":"!","node":"saved","notify_egress_drop":false}""");
        File.WriteAllText(Path.Combine(legacy, "settings.json"), """{"node":"fallback"}""");
        var result = new SettingsStore(root).Load(true);
        Assert.True(result.SubscriptionNeedsEntry);
        Assert.Null(result.Settings.Subscription);
        Assert.Equal("saved", result.Settings.Node);
        Assert.False(result.Settings.NotifyEgressDrop);
    }

    [Fact]
    public void ProxiFyreRecoveryRestoresOnlyOwnedContent()
    {
        var target = Path.Combine(root, "app-config.json");
        File.WriteAllText(target, "original");
        var first = new ProxiFyreConfig(root);
        first.Apply("session-one"u8.ToArray());
        first.Apply("session-two"u8.ToArray());
        var recovery = new ProxiFyreConfig(root);
        Assert.Equal("original", File.ReadAllText(target));
        recovery.Apply("session-three"u8.ToArray());
        File.WriteAllText(target, "external");
        recovery.Restore();
        Assert.Equal("external", File.ReadAllText(target));
    }

    [Theory]
    [InlineData("192.168.4.7/24", "192.168.4.0/24")]
    [InlineData("2001:db8:5f::13/48", "2001:db8:5f::/48")]
    [InlineData("::1", "::1/128")]
    public void NormalizesCidr(string input, string result) => Assert.Equal(result, SubnetRule.Normalize(input));

    [Fact]
    public async Task ParsesFileProvidersAndPinsOverrides()
    {
        File.WriteAllText(Path.Combine(root, "provider.yaml"), "proxies: []");
        var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
        var yaml = """
            proxies:
              - {name: direct-remote, type: socks5, server: 127.0.0.1, port: 9090}
            proxy-providers:
              folder:
                type: file
                path: provider.yaml
                override: {mptcp: true, override-expr: {interface-name: unbound}}
            """;
        var parsed = await Subscriptions.ParseAsync(Encoding.UTF8.GetBytes(yaml), output, root, "test", default);
        Assert.Equal("test", Assert.Single(parsed.Proxies)["interface-name"]);
        var provider = Assert.IsType<Dictionary<object, object>>(parsed.Providers["folder"]);
        var overrides = Assert.IsType<Dictionary<object, object>>(provider["override"]);
        Assert.Equal(false, overrides["mptcp"]);
        Assert.Equal("test", overrides["interface-name"]);
        Assert.False(overrides.ContainsKey("override-expr"));
        Assert.True(File.Exists(Path.Combine(output, "provider-0.yaml")));
    }

    [Fact]
    public async Task LaunchJobReclaimsItsProcessTree()
    {
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        using var job = new WindowsJob();
        using var child = job.Start(cmd, $"\"{cmd}\" /d /c ping -n 30 127.0.0.1 >nul", root, null, 0x08000000);
        Assert.True(job.Contains(child.Id));
        Assert.True(job.Active > 0);
        await job.StopAsync();
        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImportsNodeListsThroughAnIsolatedFileProvider(bool base64)
    {
        const string links = "ss://fixture-one\nss://fixture-two";
        var text = base64 ? Convert.ToBase64String(Encoding.UTF8.GetBytes(links)) : links;
        var parsed = await Subscriptions.ParseAsync(Encoding.UTF8.GetBytes(text), root, null, "test", default);
        Assert.Empty(parsed.Proxies);
        Assert.True(parsed.Providers.ContainsKey("subscription"));
        Assert.Equal(text, File.ReadAllText(Path.Combine(root, "subscription.txt")));
    }

    [Fact]
    public void RunningProcessCatalogReturnsFullPaths()
    {
        var entry = Assert.Single(ProcessCatalog.Snapshot(), process => process.Id == Environment.ProcessId);
        Assert.Equal(Environment.ProcessPath, entry.Path, ignoreCase: true);
        Assert.True(entry.Parent > 0);
    }

    [Fact]
    public void SubnetInteropMatchesWindowsX64Layout()
    {
        var native = typeof(SubnetFilters);
        var sizes = new Dictionary<string, int> { ["Session"] = 72, ["SubLayer"] = 72, ["Condition"] = 40, ["Filter"] = 200 };
        foreach (var (name, size) in sizes)
        {
            var type = native.GetNestedType(name, System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(type);
            Assert.Equal(size, System.Runtime.InteropServices.Marshal.SizeOf(type));
        }
    }

    [Fact]
    public void DriverDiagnosticsFollowSelectedEngine()
    {
        var launch = WindowsPlatform.Diagnostics(EngineMode.Launch);
        Assert.Contains("无需驱动", launch);
        Assert.DoesNotContain("WinpkFilter", launch);
        Assert.DoesNotContain("WFP", launch);
        var proxifyre = WindowsPlatform.Diagnostics(EngineMode.ProxiFyre);
        Assert.Contains("WinpkFilter", proxifyre);
        Assert.DoesNotContain("WFP", proxifyre);
    }

    [Fact]
    public void ProxiFyreKeepsHelpersWithTheirParentAndExcludesDisabledApps()
    {
        var bytes = ProxiFyreEngine.SerializeRules([
            new(@"C:\Chat\Chat.exe", 12001), new(@"C:\Tools\", 12002),
            new(@"C:\Chat\Worker.exe", 12001), new(@"C:\Tools\Off.exe", 0)
        ], "test", "secret");
        using var document = JsonDocument.Parse(bytes);
        var proxies = document.RootElement.GetProperty("proxies");
        Assert.Equal(2, proxies.GetArrayLength());
        Assert.Equal("127.0.0.1:12001", proxies[0].GetProperty("socks5ProxyEndpoint").GetString());
        Assert.Equal(@"C:\Chat\Worker.exe", proxies[0].GetProperty("appNames")[1].GetString());
        Assert.Equal("127.0.0.1:12002", proxies[1].GetProperty("socks5ProxyEndpoint").GetString());
        Assert.Equal(@"C:\Tools\Off.exe", document.RootElement.GetProperty("excludes")[0].GetString());
    }

    [Fact]
    public void PersistsPresetsAndIsolatedStrategyGroups()
    {
        var store = new SettingsStore(root);
        var workGroup = new StrategyGroup("g1", "AI 主备", StrategyMode.Fallback,
            [new("subA", "美国 01"), new("subB", "日本 01")], 60, 150);
        var mediaGroup = new StrategyGroup("g2", "高速测速", StrategyMode.UrlTest,
            [new("subB", "香港 01")], 45, 120);
        var presets = new AppPreset[]
        {
            new("work", "办公", [new("Cursor", @"C:\Apps\Cursor.exe", Selected: false, RouteGroupId: "g1"),
                new("Editor", @"C:\Apps\Editor.exe", RouteNode: new("subB", "日本 01"))], [workGroup], "g1"),
            new("media", "影音", [new("Chrome", @"C:\Apps\Chrome.exe")], [mediaGroup], "g2")
        };
        store.Save(new Settings().WithPresets(presets, "work"));
        var loaded = store.Load(false).Settings;
        Assert.Equal("work", loaded.CurrentPresetId);
        Assert.Equal(2, loaded.Presets.Count);
        Assert.Equal("AI 主备", Assert.Single(loaded.ActiveGroups).Name);
        Assert.Equal("g1", loaded.ActiveGroupId);
        Assert.False(loaded.ActiveApps[0].Selected);
        Assert.Equal("g1", loaded.ActiveApps[0].RouteGroupId);
        Assert.Equal(new StrategyMember("subB", "日本 01"), loaded.ActiveApps[1].RouteNode);
        Assert.Equal(2, loaded.ActiveGroups[0].Members.Count);
        Assert.Equal("subA", loaded.ActiveGroups[0].Members[0].SubscriptionId);
        var switched = loaded.WithPresets(loaded.Presets, "media");
        Assert.Equal("高速测速", Assert.Single(switched.ActiveGroups).Name);
        Assert.Equal("g2", switched.ActiveGroupId);
        Assert.Equal("Chrome", Assert.Single(switched.ActiveApps).Name);
    }

    [Fact]
    public async Task ParsesSubscriptionWithNameAndFilePrefixIsolation()
    {
        var output = Directory.CreateDirectory(Path.Combine(root, "prefixed")).FullName;
        var yaml = """
            proxies:
              - {name: "香港 01", type: socks5, server: 127.0.0.1, port: 9090}
            """;
        var a = await Subscriptions.ParseAsync(Encoding.UTF8.GetBytes(yaml), output, root, "", default, "s_subA__", "sub0_");
        var b = await Subscriptions.ParseAsync(Encoding.UTF8.GetBytes(yaml), output, root, "", default, "s_subB__", "sub1_");
        Assert.Equal("s_subA__香港 01", Assert.Single(a.Proxies)["name"]);
        Assert.Equal("s_subB__香港 01", Assert.Single(b.Proxies)["name"]);
    }

    [Fact]
    public void AutoStartXmlEscapesPathsAndUsesHighestAvailable()
    {
        var xml = AutoStart.BuildTaskXml(@"C:\Tools\A & B\PathDial.exe", @"DOMAIN\User&1");
        Assert.Contains("<RunLevel>HighestAvailable</RunLevel>", xml);
        Assert.Contains("<Arguments>--autostart</Arguments>", xml);
        Assert.Contains("<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>", xml);
        Assert.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>", xml);
        Assert.Contains("A &amp; B", xml);
        Assert.Contains("User&amp;1", xml);
    }

    [Fact]
    public void AutoStartDetectsOtherInstallations()
    {
        var xml = AutoStart.BuildTaskXml(@"C:\Tools\A & B\PathDial.exe", "User");
        Assert.Equal(@"C:\Tools\A & B\PathDial.exe", AutoStart.TargetFromXml(xml));
        Assert.Null(AutoStart.TargetFromXml(xml.Replace("<Enabled>true", "<Enabled>false")));
    }

    [Fact]
    public void PersistsProxyAndSubnetActiveStates()
    {
        var store = new SettingsStore(root);
        Assert.False(store.Load(false).Settings.ProxyActive);
        Assert.False(store.Load(false).Settings.SubnetActive);
        store.Save(new Settings { ProxyActive = true, SubnetActive = true });
        var loaded = store.Load(false).Settings;
        Assert.True(loaded.ProxyActive);
        Assert.True(loaded.SubnetActive);
    }

    public void Dispose() => Directory.Delete(root, true);
}
