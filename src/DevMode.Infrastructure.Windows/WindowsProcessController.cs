using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DevMode.Application;
using DevMode.Infrastructure.Windows.Native;

namespace DevMode.Infrastructure.Windows;

/// <summary>
/// Приостановка, возобновление и режим эффективности.
/// Приостановка делается по потокам (SuspendThread), как в Resource Monitor и PsSuspend.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsProcessController : IProcessController
{
    public void Suspend(int pid)
    {
        var suspended = new List<IntPtr>();
        try
        {
            foreach (var threadId in GetThreadIds(pid))
            {
                var thread = NativeMethods.OpenThread(NativeMethods.ThreadSuspendResume, false, (uint)threadId);
                if (thread == IntPtr.Zero)
                {
                    continue; // поток уже завершился
                }

                if (NativeMethods.SuspendThread(thread) == uint.MaxValue)
                {
                    NativeMethods.CloseHandle(thread);
                    throw new Win32Exception(Marshal.GetLastPInvokeError());
                }

                suspended.Add(thread);
            }

            TrimWorkingSet(pid); // только после заморозки: иначе страницы сразу вернутся
        }
        catch
        {
            // Частично замороженный процесс хуже любого другого состояния: размораживаем обратно.
            foreach (var thread in suspended)
            {
                NativeMethods.ResumeThread(thread);
            }

            throw;
        }
        finally
        {
            foreach (var thread in suspended)
            {
                NativeMethods.CloseHandle(thread);
            }
        }
    }

    public void Resume(int pid)
    {
        foreach (var threadId in GetThreadIds(pid))
        {
            var thread = NativeMethods.OpenThread(NativeMethods.ThreadSuspendResume, false, (uint)threadId);
            if (thread == IntPtr.Zero)
            {
                continue;
            }

            try
            {
                NativeMethods.ResumeThread(thread);
            }
            finally
            {
                NativeMethods.CloseHandle(thread);
            }
        }
    }

    public string GetPriority(int pid)
    {
        using var process = Process.GetProcessById(pid);
        return process.PriorityClass.ToString();
    }

    public void Throttle(int pid)
    {
        using var process = Process.GetProcessById(pid);
        process.PriorityClass = ProcessPriorityClass.Idle; // как «Режим эффективности» в диспетчере задач
        SetEcoQoS(pid, enabled: true);
    }

    public void Unthrottle(int pid, string originalPriority)
    {
        using var process = Process.GetProcessById(pid);
        process.PriorityClass = Enum.TryParse<ProcessPriorityClass>(originalPriority, out var priority)
            ? priority
            : ProcessPriorityClass.Normal;
        SetEcoQoS(pid, enabled: false);
    }

    private static void SetEcoQoS(int pid, bool enabled)
    {
        var handle = NativeMethods.OpenProcess(NativeMethods.ProcessSetInformation, false, (uint)pid);
        if (handle == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        try
        {
            var state = new NativeMethods.ProcessPowerThrottlingState
            {
                Version = NativeMethods.ProcessPowerThrottlingCurrentVersion,
                ControlMask = NativeMethods.ProcessPowerThrottlingExecutionSpeed,
                StateMask = enabled ? NativeMethods.ProcessPowerThrottlingExecutionSpeed : 0,
            };

            if (!NativeMethods.SetProcessInformation(handle, NativeMethods.ProcessPowerThrottling, ref state,
                    (uint)Marshal.SizeOf<NativeMethods.ProcessPowerThrottlingState>()))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }

    public bool Trim(int pid) => TrimWorkingSet(pid);

    private static bool TrimWorkingSet(int pid)
    {
        var handle = NativeMethods.OpenProcess(
            NativeMethods.ProcessQueryLimitedInformation | NativeMethods.ProcessSetQuota, false, (uint)pid);
        if (handle == IntPtr.Zero)
        {
            return false; // не критично: нет доступа или процесс уже завершился
        }

        try
        {
            return NativeMethods.EmptyWorkingSet(handle);
        }
        finally
        {
            NativeMethods.CloseHandle(handle);
        }
    }

    private static List<int> GetThreadIds(int pid)
    {
        using var process = Process.GetProcessById(pid);
        return process.Threads.Cast<ProcessThread>().Select(t => t.Id).ToList();
    }
}
