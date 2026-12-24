using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DevMode.Application;
using DevMode.Domain;
using DevMode.Infrastructure.Windows.Native;
using Microsoft.Win32;

namespace DevMode.Infrastructure.Windows;

/// <summary>Метрики системы: память, выделенная память, загрузка CPU.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSystemMetrics : ISystemMetrics
{
    private readonly Lock _gate = new();
    private (ulong Idle, ulong Total)? _previous;

    public MemoryStatus GetMemoryStatus()
    {
        var status = new NativeMethods.MemoryStatusEx { Length = (uint)Marshal.SizeOf<NativeMethods.MemoryStatusEx>() };
        if (!NativeMethods.GlobalMemoryStatusEx(ref status))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        return new MemoryStatus((long)status.TotalPhys, (long)status.AvailPhys);
    }

    public MetricsSample Sample()
    {
        var info = new NativeMethods.PerformanceInformation { Size = (uint)Marshal.SizeOf<NativeMethods.PerformanceInformation>() };
        if (!NativeMethods.GetPerformanceInfo(ref info, info.Size))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        var page = (long)info.PageSize;
        return new MetricsSample(
            (long)info.PhysicalAvailable * page,
            (long)info.PhysicalTotal * page,
            (long)info.CommitTotal * page,
            CpuPercent(),
            (int)info.ProcessCount);
    }

    /// <summary>CPU = 1 − (простой / всё время) между двумя вызовами GetSystemTimes.</summary>
    private double CpuPercent()
    {
        if (!NativeMethods.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            return 0;
        }

        // Время ядра включает простой, поэтому total = kernel + user.
        var current = (Idle: idle.Value, Total: kernel.Value + user.Value);
        lock (_gate)
        {
            var previous = _previous;
            _previous = current;
            if (previous is not { } p || current.Total <= p.Total)
            {
                return 0;
            }

            var idleDelta = current.Idle - p.Idle;
            var totalDelta = current.Total - p.Total;
            return Math.Clamp(100d * (totalDelta - idleDelta) / totalDelta, 0, 100);
        }
    }
}

/// <summary>
/// Температура через счётчик «Thermal Zone Information» — это зона ACPI, которую отдаёт
/// прошивка ноутбука. Драйвер не нужен, но честно: на многих ноутбуках значение
/// неточное, редко меняется или его нет совсем. Тогда возвращаем null и показываем «нет данных».
/// Точная температура ядер требует драйвера ядра — этого DevMode сознательно не делает.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AcpiTemperatureSensor : ITemperatureSensor, IDisposable
{
    private const string CounterPath = @"\Thermal Zone Information(*)\Temperature";
    private readonly IntPtr _query;
    private readonly IntPtr _counter;
    private readonly bool _available;

    public AcpiTemperatureSensor()
    {
        if (NativeMethods.PdhOpenQueryW(IntPtr.Zero, IntPtr.Zero, out _query) != 0)
        {
            return;
        }

        // Берём первую зону: для «звёздочки» PDH возвращает первую найденную.
        _available = NativeMethods.PdhAddEnglishCounterW(_query, CounterPath.Replace("(*)", "(_TZ.THRM)", StringComparison.Ordinal), IntPtr.Zero, out _counter) == 0
                     || NativeMethods.PdhAddEnglishCounterW(_query, CounterPath.Replace("(*)", "(_TZ.TZ00)", StringComparison.Ordinal), IntPtr.Zero, out _counter) == 0
                     || NativeMethods.PdhAddEnglishCounterW(_query, CounterPath, IntPtr.Zero, out _counter) == 0;
    }

    public double? ReadCelsius()
    {
        if (!_available || NativeMethods.PdhCollectQueryData(_query) != 0 ||
            NativeMethods.PdhGetFormattedCounterValue(_counter, NativeMethods.PdhFmtDouble, out _, out var value) != 0)
        {
            return null;
        }

        var celsius = value.DoubleValue - 273.15; // счётчик отдаёт кельвины
        return celsius is > 5 and < 125 ? celsius : null; // явный мусор не показываем
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero)
        {
            _ = NativeMethods.PdhCloseQuery(_query);
        }
    }
}

/// <summary>Службы: только остановка и запуск, тип запуска не меняется.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsServiceManager : IServiceManager
{
    public bool IsElevated => NativeMethods.IsUserAnAdmin();

    public ServiceRunState GetState(string serviceName)
    {
        try
        {
            using var service = new System.ServiceProcess.ServiceController(serviceName);
            return service.Status switch
            {
                System.ServiceProcess.ServiceControllerStatus.Running => ServiceRunState.Running,
                System.ServiceProcess.ServiceControllerStatus.Stopped => ServiceRunState.Stopped,
                _ => ServiceRunState.Other,
            };
        }
        catch (InvalidOperationException)
        {
            return ServiceRunState.NotFound;
        }
    }

    public void Stop(string serviceName, TimeSpan timeout)
    {
        using var service = new System.ServiceProcess.ServiceController(serviceName);
        if (!service.CanStop)
        {
            throw new InvalidOperationException("служба не поддерживает остановку");
        }

        service.Stop();
        Wait(service, System.ServiceProcess.ServiceControllerStatus.Stopped, timeout);
    }

    public void Start(string serviceName, TimeSpan timeout)
    {
        using var service = new System.ServiceProcess.ServiceController(serviceName);
        if (service.Status == System.ServiceProcess.ServiceControllerStatus.Running)
        {
            return;
        }

        service.Start();
        Wait(service, System.ServiceProcess.ServiceControllerStatus.Running, timeout);
    }

    private static void Wait(System.ServiceProcess.ServiceController service, System.ServiceProcess.ServiceControllerStatus status, TimeSpan timeout)
    {
        try
        {
            service.WaitForStatus(status, timeout);
        }
        catch (System.ServiceProcess.TimeoutException ex)
        {
            throw new TimeoutException(ex.Message, ex);
        }
    }
}

/// <summary>
/// Автозагрузка через StartupApproved — ровно как кнопка «Отключить» в диспетчере задач.
/// Сами записи Run не удаляются, поэтому включить обратно можно и в DevMode, и в диспетчере.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsStartupManager(TimeProvider clock) : IStartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRun = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedFolder = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    public IReadOnlyList<StartupEntry> List()
    {
        var result = new List<StartupEntry>();
        ReadRun(Registry.CurrentUser, StartupLocation.CurrentUserRun, result);
        ReadRun(Registry.LocalMachine, StartupLocation.LocalMachineRun, result);

        var folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        if (Directory.Exists(folder))
        {
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedFolder);
            foreach (var file in Directory.EnumerateFiles(folder).Where(f => !f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)))
            {
                var name = Path.GetFileName(file);
                result.Add(new StartupEntry(name, file, StartupLocation.UserStartupFolder,
                    StartupApproved.IsEnabled(approved?.GetValue(name) as byte[])));
            }
        }

        return result.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void SetEnabled(StartupEntry entry, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var (root, path) = entry.Location switch
        {
            StartupLocation.CurrentUserRun => (Registry.CurrentUser, ApprovedRun),
            StartupLocation.LocalMachineRun => (Registry.LocalMachine, ApprovedRun),
            _ => (Registry.CurrentUser, ApprovedFolder),
        };

        try
        {
            using var key = root.CreateSubKey(path, writable: true);
            key.SetValue(entry.Name, StartupApproved.Create(enabled, clock.GetUtcNow()), RegistryValueKind.Binary);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new InvalidOperationException("Для программ «для всех пользователей» нужен запуск от имени администратора.", ex);
        }
    }

    private static void ReadRun(RegistryKey root, StartupLocation location, List<StartupEntry> result)
    {
        using var run = root.OpenSubKey(RunKey);
        using var approved = root.OpenSubKey(ApprovedRun);
        if (run is null)
        {
            return;
        }

        foreach (var name in run.GetValueNames().Where(n => n.Length > 0))
        {
            result.Add(new StartupEntry(name, run.GetValue(name)?.ToString() ?? string.Empty, location,
                StartupApproved.IsEnabled(approved?.GetValue(name) as byte[])));
        }
    }
}

/// <summary>
/// `devmode run`: запуск команды в Job Object с потолком CPU и лимитом памяти.
/// Все дочерние процессы (например, MSBuild-узлы) попадают в ту же группу и в те же лимиты.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsJobRunner : IJobRunner
{
    public int Run(JobLimits limits, string fileName, IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var job = NativeMethods.CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        try
        {
            ConfigureLimits(job, limits);

            var start = new ProcessStartInfo(fileName) { UseShellExecute = false };
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start) ?? throw new InvalidOperationException($"Не удалось запустить {fileName}");

            // Процесс попадает в группу сразу после старта; дочерние процессы, созданные позже, наследуют её.
            if (!NativeMethods.AssignProcessToJobObject(job, process.Handle))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            process.WaitForExit();
            return process.ExitCode;
        }
        finally
        {
            NativeMethods.CloseHandle(job); // KILL_ON_JOB_CLOSE: если devmode закрыли, сборка не останется висеть
        }
    }

    private static void ConfigureLimits(IntPtr job, JobLimits limits)
    {
        var extended = new NativeMethods.JobObjectExtendedLimitInformationStruct();
        extended.BasicLimitInformation.LimitFlags = NativeMethods.JobObjectLimitKillOnJobClose;
        if (limits.MemoryMegabytes is { } mb)
        {
            extended.BasicLimitInformation.LimitFlags |= NativeMethods.JobObjectLimitJobMemory;
            extended.JobMemoryLimit = (nuint)((long)mb * 1024 * 1024);
        }

        if (!NativeMethods.SetInformationJobObject(job, NativeMethods.JobObjectExtendedLimitInformation, ref extended,
                (uint)Marshal.SizeOf<NativeMethods.JobObjectExtendedLimitInformationStruct>()))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        if (limits.CpuPercent is { } cpu)
        {
            var rate = new NativeMethods.JobObjectCpuRateControlInformationStruct
            {
                ControlFlags = NativeMethods.JobObjectCpuRateControlEnable | NativeMethods.JobObjectCpuRateControlHardCap,
                CpuRate = (uint)Math.Clamp(cpu, 1, 100) * 100,
            };
            if (!NativeMethods.SetCpuRateJobObject(job, NativeMethods.JobObjectCpuRateControlInformation, ref rate,
                    (uint)Marshal.SizeOf<NativeMethods.JobObjectCpuRateControlInformationStruct>()))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }
        }
    }
}
