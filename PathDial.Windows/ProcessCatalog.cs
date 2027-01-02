using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PathDial.Core;

namespace PathDial.Windows;

public sealed record RunningApp(string Name, string Path, int Count);
internal sealed record RunningProcess(int Id, int Parent, DateTime Started, string Path);

public static class ProcessCatalog
{
    private static readonly string SystemRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
    internal static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    internal static bool IsSystem(string path) => path.StartsWith(SystemRoot, StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<RunningApp> Apps() => Snapshot()
        .Where(item => item.Id != Environment.ProcessId && !IsSystem(item.Path))
        .GroupBy(item => item.Path, Paths)
        .Select(group => new RunningApp(Path.GetFileNameWithoutExtension(group.Key), group.Key, group.Count()))
        .OrderByDescending(app => app.Count).ThenBy(app => app.Name, Paths).ToArray();

    internal static IReadOnlyList<RunningProcess> Snapshot()
    {
        using var handle = CreateToolhelp32Snapshot(2, 0);
        var result = new List<RunningProcess>();
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (handle.IsInvalid || !Process32First(handle, ref entry)) return result;
        var path = new StringBuilder(32768);
        do
        {
            using var process = OpenProcess(0x1000, false, entry.Id);
            if (process.IsInvalid) continue;
            path.Clear();
            var length = path.Capacity;
            if (QueryFullProcessImageName(process, 0, path, ref length) &&
                GetProcessTimes(process, out var created, out _, out _, out _))
                result.Add(new((int)entry.Id, (int)entry.Parent, DateTime.FromFileTimeUtc(created), path.ToString()));
        } while (Process32Next(handle, ref entry));
        return result;
    }

    internal static AppProfile[] Validate(IEnumerable<AppProfile> apps, HashSet<string> forbidden, bool packages = false)
    {
        var result = new List<AppProfile>();
        foreach (var app in apps)
        {
            if (!Path.IsPathFullyQualified(app.Path) || !app.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                throw new PathDialException($"应用「{app.Name}」需要有效的 EXE 完整路径。");
            var full = Path.GetFullPath(app.Path);
            if (forbidden.Contains(full))
                throw new PathDialException("请从代理列表中移除 PathDial、Mihomo 或接管引擎。");
            if (!File.Exists(full) && !(packages && ProxiFyreEngine.PackagePrefix(full) is not null))
                throw new PathDialException($"找不到应用「{app.Name}」的主程序。");
            var extras = app.ExtraPaths
                .Where(p => Path.IsPathFullyQualified(p) && p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFullPath)
                .Where(p => !Paths.Equals(p, full) && !forbidden.Contains(p) && File.Exists(p))
                .Distinct(Paths)
                .ToArray();
            result.Add(app with { Path = full, ExtraPaths = extras });
        }
        return result.DistinctBy(app => app.Path, Paths).ToArray();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, Id;
        public nuint Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string Executable;
    }


    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(SafeFileHandle process, int flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(SafeFileHandle process, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW", SetLastError = true)]
    private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", EntryPoint = "Process32NextW", SetLastError = true)]
    private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);
}

internal sealed class AppTrees
{
    private Dictionary<(int Pid, DateTime Created), string> known = new();

    internal IReadOnlyList<(RunningProcess Process, string Root)> Scan(AppProfile[] apps,
        Func<string, string?> prefix, Func<RunningProcess, bool> excluded)
    {
        var paths = apps.Select(app => (app.Path, Prefix: prefix(app.Path), Extras: app.ExtraPaths)).ToArray();
        var roots = paths.Select(entry => entry.Path).ToHashSet(ProcessCatalog.Paths);
        var processes = ProcessCatalog.Snapshot().Where(process => !excluded(process)).ToArray();
        var parents = processes.ToLookup(process => process.Parent);
        var matches = new Dictionary<(int, DateTime), (RunningProcess Process, string Root)>();
        foreach (var process in processes)
        {
            var identity = (process.Id, process.Started);
            var root = paths.FirstOrDefault(entry => ProcessCatalog.Paths.Equals(entry.Path, process.Path) ||
                entry.Extras.Any(extra => ProcessCatalog.Paths.Equals(extra, process.Path)) ||
                entry.Prefix is not null && process.Path.StartsWith(entry.Prefix, StringComparison.OrdinalIgnoreCase)).Path;
            if (root is null && known.TryGetValue(identity, out var previous) && roots.Contains(previous))
                root = previous;
            if (root is not null) matches[identity] = (process, root);
        }
        var queue = new Queue<(RunningProcess Process, string Root)>(matches.Values);
        while (queue.TryDequeue(out var parent))
            foreach (var child in parents[parent.Process.Id])
                if (child.Started >= parent.Process.Started && matches.TryAdd((child.Id, child.Started), (child, parent.Root)))
                    queue.Enqueue((child, parent.Root));
        known = matches.ToDictionary(item => item.Key, item => item.Value.Root);
        return matches.Values.ToArray();
    }

    internal void Reset() => known.Clear();
}
