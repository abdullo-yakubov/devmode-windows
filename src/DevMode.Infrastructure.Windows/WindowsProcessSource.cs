using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DevMode.Application;
using DevMode.Domain;
using DevMode.Infrastructure.Windows.Native;

namespace DevMode.Infrastructure.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsProcessSource : IProcessSource
{
    public IReadOnlyList<ProcessSnapshot> GetProcesses()
    {
        var parents = ReadParentPids();
        var foregroundPid = GetForegroundPid();
        var result = new List<ProcessSnapshot>();

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    result.Add(new ProcessSnapshot(
                        process.Id,
                        parents.GetValueOrDefault(process.Id),
                        process.ProcessName,
                        process.PrivateMemorySize64,
                        process.SessionId,
                        process.Id == foregroundPid));
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Процесс завершился или к нему нет доступа — пропускаем.
                }
            }
        }

        return result;
    }

    public DateTimeOffset? GetStartTime(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return new DateTimeOffset(process.StartTime.ToUniversalTime(), TimeSpan.Zero);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static unsafe Dictionary<int, int> ReadParentPids()
    {
        var map = new Dictionary<int, int>();
        var snapshot = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.Th32csSnapProcess, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
        {
            return map;
        }

        try
        {
            var entry = new NativeMethods.ProcessEntry32 { Size = (uint)sizeof(NativeMethods.ProcessEntry32) };
            if (!NativeMethods.Process32First(snapshot, ref entry))
            {
                return map;
            }

            do
            {
                map[(int)entry.ProcessId] = (int)entry.ParentProcessId;
            }
            while (NativeMethods.Process32Next(snapshot, ref entry));
        }
        finally
        {
            NativeMethods.CloseHandle(snapshot);
        }

        return map;
    }

    private static int GetForegroundPid()
    {
        var window = NativeMethods.GetForegroundWindow();
        if (window == IntPtr.Zero)
        {
            return -1;
        }

        _ = NativeMethods.GetWindowThreadProcessId(window, out var pid);
        return (int)pid;
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsSystemMetrics : ISystemMetrics
{
    public MemoryStatus GetMemoryStatus()
    {
        var status = new NativeMethods.MemoryStatusEx { Length = (uint)Marshal.SizeOf<NativeMethods.MemoryStatusEx>() };
        if (!NativeMethods.GlobalMemoryStatusEx(ref status))
        {
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
        }

        return new MemoryStatus((long)status.TotalPhys, (long)status.AvailPhys);
    }
}
