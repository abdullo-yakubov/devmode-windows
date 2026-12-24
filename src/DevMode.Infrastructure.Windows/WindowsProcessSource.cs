using System.Diagnostics;
using System.Runtime.Versioning;
using DevMode.Application;
using DevMode.Domain;
using DevMode.Infrastructure.Windows.Native;

namespace DevMode.Infrastructure.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsProcessSource : IProcessSource
{
    private static readonly TimeSpan CpuWindow = TimeSpan.FromMilliseconds(500);

    public IReadOnlyList<ProcessSnapshot> GetProcesses(bool measureCpu = false)
    {
        var parents = ReadParentPids();
        var foregroundPid = GetForegroundPid();
        var cpu = measureCpu ? MeasureCpu() : new Dictionary<int, double>();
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
                        process.Id == foregroundPid,
                        cpu.GetValueOrDefault(process.Id)));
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

    /// <summary>Загрузка CPU каждым процессом: разница процессорного времени за 0,5 с.</summary>
    private static Dictionary<int, double> MeasureCpu()
    {
        var first = ReadCpuTimes();
        Thread.Sleep(CpuWindow);
        var second = ReadCpuTimes();
        var cores = Environment.ProcessorCount;
        var result = new Dictionary<int, double>();
        foreach (var (pid, time) in second)
        {
            if (first.TryGetValue(pid, out var before))
            {
                result[pid] = Math.Clamp(100 * (time - before).TotalMilliseconds / CpuWindow.TotalMilliseconds / cores, 0, 100);
            }
        }

        return result;
    }

    private static Dictionary<int, TimeSpan> ReadCpuTimes()
    {
        var times = new Dictionary<int, TimeSpan>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    times[process.Id] = process.TotalProcessorTime;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    // нет доступа к системному процессу — пропускаем
                }
            }
        }

        return times;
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
