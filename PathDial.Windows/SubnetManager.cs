using System.Net;
using System.Text.Json;
using PathDial.Core;

namespace PathDial.Windows;

public sealed class SubnetManager(WindowsPlatform platform, SettingsStore store) : IAsyncDisposable
{
    private readonly SemaphoreSlim gate = new(1);
    private readonly string journal = Path.Combine(Path.GetDirectoryName(store.CurrentFile)!, "subnet-routes.json");
    private readonly List<Change> changes = [];
    private SubnetFilters? filters;
    private IAsyncDisposable? ownership;

    public async Task<string> ApplyAsync(IReadOnlyList<SubnetRule> rules, CancellationToken cancellation)
    {
        await gate.WaitAsync(cancellation);
        try
        {
            var enabled = rules.Where(rule => rule.Enabled).Select(rule =>
            {
                if (rule.Mode is not (SubnetRule.Pin or SubnetRule.Restrict) || string.IsNullOrWhiteSpace(rule.Interface))
                    throw new PathDialException("请检查规则类型和网卡。");
                return rule with { Subnet = SubnetRule.Normalize(rule.Subnet) };
            }).ToArray();
            await ClearCoreAsync(recoverJournal: true);
            if (enabled.Length == 0) return "没有启用的规则。";
            if (!WindowsPlatform.Administrator) throw new PathDialException("应用网段规则需要管理员权限。");
            ownership = await platform.AcquireAsync("subnet", cancellation);
            try
            {
                var adapters = (await WindowsPlatform.PhysicalAdaptersAsync(cancellation))
                    .ToDictionary(adapter => adapter.Name, StringComparer.OrdinalIgnoreCase);
                var routes = await ReadRoutesAsync(cancellation);
                var messages = new List<string>();
                filters = new(enabled, adapters, messages);
                foreach (var rule in enabled.DistinctBy(item => (item.Interface, item.Subnet)))
                {
                    if (!adapters.TryGetValue(rule.Interface, out var adapter) || !adapter.Online) continue;
                    if (routes.Any(route => route.InterfaceIndex == adapter.Index && route.DestinationPrefix == rule.Subnet)) continue;
                    var prefix = rule.Subnet.Contains(':') ? "::/0" : "0.0.0.0/0";
                    var gateway = routes.Where(route => route.InterfaceIndex == adapter.Index && route.DestinationPrefix == prefix)
                        .OrderBy(route => route.RouteMetric).FirstOrDefault();
                    if (gateway is null)
                    {
                        messages.Add($"网卡「{adapter.Name}」没有默认网关，{rule.Subnet} 的路由未添加。");
                        continue;
                    }
                    var route = gateway with { DestinationPrefix = rule.Subnet, RouteMetric = 5 };
                    await ChangeAsync(new(route, null), "New-NetRoute", messages, cancellation);
                }

                var restricted = enabled.Where(rule => rule.Mode == SubnetRule.Restrict)
                    .Select(rule => rule.Interface).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var indexes = adapters.Values.Where(adapter => adapter.Online && restricted.Contains(adapter.Name))
                    .Select(adapter => adapter.Index).ToHashSet();
                foreach (var route in routes.Where(route => indexes.Contains(route.InterfaceIndex) &&
                    route.DestinationPrefix is "0.0.0.0/0" or "::/0" && route.RouteMetric < 9000))
                    await ChangeAsync(new(route with { RouteMetric = 9000 }, route.RouteMetric), "Set-NetRoute", messages, cancellation);
                return $"已应用 {enabled.Length} 条网段规则，{filters.Count} 条过滤规则，新增 {changes.Count(change => change.PriorMetric is null)} 条路由。 " +
                    string.Join(" ", messages);
            }
            catch
            {
                await ClearCoreAsync(recoverJournal: false);
                throw;
            }
        }
        finally { gate.Release(); }
    }

    public async Task ClearAsync(CancellationToken cancellation)
    {
        await gate.WaitAsync(cancellation);
        try { await ClearCoreAsync(recoverJournal: true); }
        finally { gate.Release(); }
    }

    private async Task ChangeAsync(Change change, string command, List<string> messages, CancellationToken cancellation)
    {
        var route = change.Route;
        changes.Add(change);
        WriteJournal();
        try
        {
            await WindowsPlatform.PowerShellAsync($"{command} {Arguments(route)} -RouteMetric {route.RouteMetric} | Out-Null",
                cancellation);
        }
        catch (PathDialException error)
        {
            var now = await ReadRoutesAsync(CancellationToken.None);
            if (!now.Any(item => item == route)) { changes.Remove(change); WriteJournal(); }
            messages.Add($"路由 {route.DestinationPrefix} (ifIndex {route.InterfaceIndex}) 应用失败。{error.Message}");
        }
    }

    private async Task ClearCoreAsync(bool recoverJournal)
    {
        if (ownership is null && recoverJournal && File.Exists(journal))
        {
            if (!WindowsPlatform.Administrator) throw new PathDialException("恢复上次网段会话的路由需要管理员权限。");
            ownership = await platform.AcquireAsync("subnet", CancellationToken.None);
            try
            {
                changes.Clear();
                changes.AddRange(JsonSerializer.Deserialize<List<Change>>(File.ReadAllBytes(journal)) ?? []);
            }
            catch
            {
                await ownership.DisposeAsync();
                ownership = null;
                throw;
            }
        }
        if (ownership is null) return;
        try
        {
            if (changes.Count > 0)
            {
                var current = await ReadRoutesAsync(CancellationToken.None);
                foreach (var change in changes.ToArray().Reverse())
                {
                    var route = change.Route;
                    if (current.Contains(route))
                    {
                        var selector = $"Get-NetRoute {Arguments(route)} | Where-Object RouteMetric -eq {route.RouteMetric}";
                        var action = change.PriorMetric is ushort prior ? $"Set-NetRoute -RouteMetric {prior}" : "Remove-NetRoute -Confirm:$false";
                        await WindowsPlatform.PowerShellAsync($"({selector}) | {action} | Out-Null", CancellationToken.None);
                    }
                    changes.Remove(change);
                    WriteJournal();
                }
            }
        }
        finally
        {
            try { filters?.Dispose(); }
            finally
            {
                filters = null;
                await ownership.DisposeAsync();
                ownership = null;
            }
        }
    }

    private static string Arguments(Route route)
    {
        var prefix = route.DestinationPrefix is "0.0.0.0/0" or "::/0" ? route.DestinationPrefix :
            SubnetRule.Normalize(route.DestinationPrefix);
        if (!IPAddress.TryParse(route.NextHop, out var hop) || route.InterfaceIndex <= 0)
            throw new PathDialException("Windows 返回的路由数据无效。");
        return $"-DestinationPrefix '{prefix}' -InterfaceIndex {route.InterfaceIndex} -NextHop '{hop}' -PolicyStore ActiveStore";
    }

    private static async Task<Route[]> ReadRoutesAsync(CancellationToken cancellation)
    {
        var json = await WindowsPlatform.PowerShellAsync(
            "ConvertTo-Json -InputObject @(Get-NetRoute -PolicyStore ActiveStore | Select-Object DestinationPrefix,InterfaceIndex,NextHop,RouteMetric) -Compress",
            cancellation);
        return JsonSerializer.Deserialize<Route[]>(json) ?? [];
    }

    private void WriteJournal()
    {
        if (changes.Count == 0) File.Delete(journal);
        else AtomicFile.Write(journal, JsonSerializer.SerializeToUtf8Bytes(changes));
    }

    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync();
        try { await ClearCoreAsync(recoverJournal: false); }
        finally { gate.Release(); }
    }

    private sealed record Route(string DestinationPrefix, int InterfaceIndex, string NextHop, ushort RouteMetric);
    private sealed record Change(Route Route, ushort? PriorMetric);
}
