using System.Buffers.Binary;
using System.Net;
using System.Runtime.InteropServices;
using PathDial.Core;

namespace PathDial.Windows;

internal sealed class SubnetFilters : IDisposable
{
    private static readonly Guid V4 = new("c38d57d1-05a7-4c33-904f-7fbceee60e82");
    private static readonly Guid V6 = new("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
    private static readonly Guid Remote = new("b235ae9a-1d64-49b8-a44c-5ff3d9095045");
    private static readonly Guid Interface = new("4cd62a49-59c3-4969-b7f3-bda5d32890a4");
    private static readonly Guid Protocol = new("3971ef2b-623e-4f9a-8cb1-6e79b806b9a7");
    private static readonly Guid RemotePort = new("c35a604d-d22b-4e1a-91b4-68f674ee674b");
    private readonly Guid restrict = Guid.NewGuid();
    private readonly Guid pin = Guid.NewGuid();
    private IntPtr engine;

    internal int Count { get; private set; }

    internal SubnetFilters(IReadOnlyList<SubnetRule> rules, IReadOnlyDictionary<string, Adapter> adapters,
        List<string> messages)
    {
        var config = new Session { Display = new("PathDial 网段分流", null), Flags = 1, Wait = 5000 };
        Check(EngineOpen(null, 10, IntPtr.Zero, ref config, out engine), "打开 WFP");
        try
        {
            Check(TransactionBegin(engine, 0), "启动 WFP 事务");
            try
            {
                AddLayer(restrict, 0x7ff0, "PathDial 网卡专网限制");
                AddLayer(pin, 0x7fe0, "PathDial 网段强制绑定");
                var luids = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
                foreach (var adapter in adapters.Values)
                    if (adapter.Online && ConvertInterfaceIndexToLuid((uint)adapter.Index, out var luid) == 0)
                        luids[adapter.Name] = luid;

                foreach (var group in rules.Where(rule => rule.Mode == SubnetRule.Restrict).GroupBy(rule => rule.Interface))
                {
                    if (!luids.TryGetValue(group.Key, out var luid))
                    {
                        messages.Add($"网卡「{group.Key}」离线或无法识别，专网限制暂未生效。");
                        continue;
                    }
                    foreach (var subnet in group.Select(rule => rule.Subnet).Concat(
                        ["127.0.0.0/8", "169.254.0.0/16", "255.255.255.255/32", "::1/128", "fe80::/10"]).Distinct())
                        Add("允许 " + subnet, restrict, subnet.Contains(':') ? V6 : V4, true, luid, subnet);
                    Add("允许 DHCPv4", restrict, V4, true, luid, port: 67);
                    Add("允许 DHCPv6", restrict, V6, true, luid, port: 547);
                    Add($"阻断 {group.Key} 其他 IPv4", restrict, V4, false, luid);
                    Add($"阻断 {group.Key} 其他 IPv6", restrict, V6, false, luid);
                }

                foreach (var group in rules.Where(rule => rule.Mode == SubnetRule.Pin).GroupBy(rule => rule.Subnet))
                {
                    var layer = group.Key.Contains(':') ? V6 : V4;
                    foreach (var rule in group.DistinctBy(item => item.Interface, StringComparer.OrdinalIgnoreCase))
                    {
                        if (luids.TryGetValue(rule.Interface, out var luid))
                            Add($"允许 {rule.Subnet} 通过 {rule.Interface}", pin, layer, true, luid, rule.Subnet);
                        else messages.Add($"网卡「{rule.Interface}」离线，{rule.Subnet} 在该网卡的允许规则暂未应用。");
                    }
                    Add($"阻断 {group.Key} 通过其他网卡", pin, layer, false, subnet: group.Key);
                }
                Check(TransactionCommit(engine), "提交 WFP 规则");
            }
            catch { _ = TransactionAbort(engine); throw; }
        }
        catch { Dispose(); throw; }
    }

    private void AddLayer(Guid key, ushort weight, string name)
    {
        var layer = new SubLayer { Key = key, Display = new(name, null), Weight = weight };
        Check(SubLayerAdd(engine, ref layer, IntPtr.Zero), $"创建 WFP 子层「{name}」");
    }

    private void Add(string name, Guid subLayer, Guid layer, bool permit, ulong? luid = null, string? subnet = null,
        ushort? port = null)
    {
        var allocations = new List<IntPtr>();
        var conditions = new List<Condition>();
        IntPtr Allocate(byte[] bytes)
        {
            var pointer = Marshal.AllocHGlobal(bytes.Length);
            allocations.Add(pointer);
            Marshal.Copy(bytes, 0, pointer, bytes.Length);
            return pointer;
        }

        try
        {
            if (luid is ulong id)
                conditions.Add(new(Interface, 0, new(4, (nuint)Allocate(BitConverter.GetBytes(id)))));
            if (subnet is not null)
            {
                var parts = subnet.Split('/');
                var address = IPAddress.Parse(parts[0]).GetAddressBytes();
                var prefix = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
                byte[] mask;
                if (address.Length == 4)
                {
                    mask = new byte[8];
                    BinaryPrimitives.WriteUInt32LittleEndian(mask, BinaryPrimitives.ReadUInt32BigEndian(address));
                    BinaryPrimitives.WriteUInt32LittleEndian(mask.AsSpan(4), uint.MaxValue << (32 - prefix));
                }
                else mask = [.. address, (byte)prefix];
                conditions.Add(new(Remote, 0, new(address.Length == 4 ? 0x100u : 0x101u, (nuint)Allocate(mask))));
            }
            if (port is ushort udp)
            {
                conditions.Add(new(Protocol, 0, new(1, 17)));
                conditions.Add(new(RemotePort, 0, new(2, udp)));
            }
            var size = Marshal.SizeOf<Condition>();
            var table = Marshal.AllocHGlobal(size * conditions.Count);
            allocations.Add(table);
            for (var i = 0; i < conditions.Count; i++)
                Marshal.StructureToPtr(conditions[i], table + i * size, false);
            var filter = new Filter
            {
                Key = Guid.NewGuid(), Display = new(name, null), Layer = layer, SubLayer = subLayer,
                Weight = new(1, permit ? 10u : 5u), ConditionCount = (uint)conditions.Count,
                Conditions = table, Action = new() { Type = permit ? 0x1002u : 0x1001u }
            };
            Check(FilterAdd(engine, ref filter, IntPtr.Zero, out _), $"写入 WFP 规则「{name}」");
            Count++;
        }
        finally { foreach (var allocation in allocations) Marshal.FreeHGlobal(allocation); }
    }

    internal static void Check(uint code, string action)
    {
        if (code != 0) throw new PathDialException($"{action}失败（Windows 0x{code:X8}）。");
    }

    public void Dispose()
    {
        if (engine == IntPtr.Zero) return;
        Check(EngineClose(engine), "释放网段过滤规则");
        engine = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private readonly record struct Display(
        [field: MarshalAs(UnmanagedType.LPWStr)] string Name, [field: MarshalAs(UnmanagedType.LPWStr)] string? Description);
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public uint Size; public IntPtr Data; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Session
    {
        public Guid Key;
        public Display Display;
        public uint Flags, Wait, Pid;
        public IntPtr Sid, User;
        public int Kernel;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct SubLayer
    {
        public Guid Key;
        public Display Display;
        public uint Flags;
        public IntPtr Provider;
        public Blob Data;
        public ushort Weight;
    }
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Value(uint Type, nuint Data);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Condition(Guid Key, uint Match, Value Value);
    [StructLayout(LayoutKind.Sequential)]
    private struct Action { public uint Type; public Guid FilterType; }
    [StructLayout(LayoutKind.Explicit)]
    private struct Context
    {
        [FieldOffset(0)] public ulong Raw;
        [FieldOffset(0)] public Guid Provider;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Filter
    {
        public Guid Key;
        public Display Display;
        public uint Flags;
        public IntPtr Provider;
        public Blob Data;
        public Guid Layer, SubLayer;
        public Value Weight;
        public uint ConditionCount;
        public IntPtr Conditions;
        public Action Action;
        public Context Context;
        public IntPtr Reserved;
        public ulong Id;
        public Value EffectiveWeight;
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint ConvertInterfaceIndexToLuid(uint index, out ulong luid);
    [DllImport("fwpuclnt.dll", EntryPoint = "FwpmEngineOpen0", CharSet = CharSet.Unicode)]
    private static extern uint EngineOpen(string? server, uint auth, IntPtr identity, ref Session session, out IntPtr engine);
    [DllImport("fwpuclnt.dll", EntryPoint = "FwpmEngineClose0")]
    private static extern uint EngineClose(IntPtr engine);
    [DllImport("fwpuclnt.dll", EntryPoint = "FwpmTransactionBegin0")]
    private static extern uint TransactionBegin(IntPtr engine, uint flags);
    [DllImport("fwpuclnt.dll", EntryPoint = "FwpmTransactionCommit0")]
    private static extern uint TransactionCommit(IntPtr engine);
    [DllImport("fwpuclnt.dll", EntryPoint = "FwpmTransactionAbort0")]
    private static extern uint TransactionAbort(IntPtr engine);
    [DllImport("fwpuclnt.dll", EntryPoint = "FwpmSubLayerAdd0")]
    private static extern uint SubLayerAdd(IntPtr engine, ref SubLayer layer, IntPtr descriptor);
    [DllImport("fwpuclnt.dll", EntryPoint = "FwpmFilterAdd0")]
    private static extern uint FilterAdd(IntPtr engine, ref Filter filter, IntPtr descriptor, out ulong id);
}
