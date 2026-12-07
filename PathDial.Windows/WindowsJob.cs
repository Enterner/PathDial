using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PathDial.Windows;

internal sealed class WindowsJob : IDisposable
{
    private readonly SafeFileHandle handle;

    internal WindowsJob()
    {
        handle = CreateJobObject(IntPtr.Zero, null);
        try
        {
            if (handle.IsInvalid) throw new Win32Exception();
            var limits = new ExtendedLimits { Basic = new() { Flags = 0x2000 } };
            if (!SetInformationJobObject(handle, 9, ref limits, Marshal.SizeOf<ExtendedLimits>()))
                throw new Win32Exception();
        }
        catch { handle.Dispose(); throw; }
    }

    internal Process Start(string executable, string command, string directory,
        IReadOnlyDictionary<string, string>? environment, uint flags)
    {
        var block = environment is null ? IntPtr.Zero : Marshal.StringToHGlobalUni(
            string.Join('\0', environment.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair => pair.Key + "=" + pair.Value)) + "\0");
        var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>() };
        try
        {
            var commandLine = new System.Text.StringBuilder(command);
            if (!CreateProcess(executable, commandLine, IntPtr.Zero, IntPtr.Zero, false, flags | 0x404,
                block, directory, ref startup, out var result))
                throw new Win32Exception();
            using var process = new SafeFileHandle(result.Process, ownsHandle: true);
            using var thread = new SafeFileHandle(result.Thread, ownsHandle: true);
            try
            {
                if (!AssignProcessToJobObject(handle, process))
                    throw new Win32Exception();
                var running = Process.GetProcessById(result.ProcessId);
                if (ResumeThread(thread) == uint.MaxValue)
                {
                    running.Dispose();
                    throw new Win32Exception();
                }
                return running;
            }
            catch
            {
                TerminateProcess(process, 1);
                throw;
            }
        }
        finally { Marshal.FreeHGlobal(block); }
    }

    internal bool Contains(int pid)
    {
        using var process = OpenProcess(0x1000, false, pid);
        return !process.IsInvalid && IsProcessInJob(process, handle, out var contained) && contained;
    }

    internal int Active => QueryInformationJobObject(handle, 1, out var info, Marshal.SizeOf<Accounting>(), IntPtr.Zero)
        ? (int)info.Active : 0;

    internal async Task StopAsync()
    {
        if (handle.IsClosed) return;
        try
        {
            if (Active == 0) return;
            if (!TerminateJobObject(handle, 1)) throw new Win32Exception();
            for (var attempt = 0; attempt < 100 && Active > 0; attempt++)
                await Task.Delay(20);
            if (Active > 0) throw new TimeoutException("Windows 进程树未能及时退出。");
        }
        finally { Dispose(); }
    }

    public void Dispose() => handle.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint WorkingSetMin, WorkingSetMax;
        public uint ProcessLimit;
        public nuint Affinity;
        public uint Priority, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong Reads, Writes, Other, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Accounting
    {
        public long User, Kernel, PeriodUser, PeriodKernel;
        public uint Faults, Total, Active, Terminated;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCount, YCount, Fill, Flags;
        public short Show, ReservedCount;
        public IntPtr ReservedBytes, In, Out, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref ExtendedLimits info, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int kind, out Accounting info, int size, IntPtr returned);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, System.Text.StringBuilder command, IntPtr processAttributes,
        IntPtr threadAttributes, bool inherit, uint flags, IntPtr environment, string directory,
        ref StartupInfo startup, out ProcessInfo process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeFileHandle process);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(SafeFileHandle thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(SafeFileHandle job, uint code);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(SafeFileHandle process, uint code);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsProcessInJob(SafeFileHandle process, SafeFileHandle job, out bool result);
}
