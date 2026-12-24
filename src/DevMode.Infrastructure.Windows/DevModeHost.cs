using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DevMode.Application;
using DevMode.Infrastructure.Windows.Native;

namespace DevMode.Infrastructure.Windows;

/// <summary>Сборка зависимостей в одном месте (Composition Root) — без DI-контейнера, его здесь не нужно.</summary>
[SupportedOSPlatform("windows")]
public sealed class DevModeHost : IDisposable
{
    private readonly AcpiTemperatureSensor _temperature;

    public DevModeHost(string? profilesDirectory = null)
    {
        StateDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DevMode");
        ProfilesDirectory = profilesDirectory ?? Path.Combine(AppContext.BaseDirectory, "profiles");
        var clock = TimeProvider.System;

        Processes = new WindowsProcessSource();
        Metrics = new WindowsSystemMetrics();
        Profiles = new JsonProfileStore(ProfilesDirectory);
        Journal = new FileJournalStore(Path.Combine(StateDirectory, "journal.json"));
        Stats = new JsonStatsStore(Path.Combine(StateDirectory, "stats.json"), clock);
        History = new JsonUsageHistory(Path.Combine(StateDirectory, "usage.json"));
        Settings = new SettingsStore(Path.Combine(StateDirectory, "settings.json"));
        Startup = new WindowsStartupManager(clock);
        Jobs = new WindowsJobRunner();
        _temperature = new AcpiTemperatureSensor();

        Modes = new ModeService(new ModeDependencies(
            Processes,
            new WindowsProcessController(),
            new WindowsPowerManager(StateDirectory),
            new WindowsServiceManager(),
            Metrics,
            Journal,
            Stats,
            History,
            clock));
    }

    public string StateDirectory { get; }

    public string ProfilesDirectory { get; }

    public string ReportsDirectory => Path.Combine(StateDirectory, "reports");

    public IProcessSource Processes { get; }

    public ISystemMetrics Metrics { get; }

    public IProfileStore Profiles { get; }

    public IJournalStore Journal { get; }

    public IStatsStore Stats { get; }

    public IUsageHistory History { get; }

    public SettingsStore Settings { get; }

    public IStartupManager Startup { get; }

    public IJobRunner Jobs { get; }

    public ITemperatureSensor Temperature => _temperature;

    public ModeService Modes { get; }

    /// <summary>Сколько времени не было ввода с клавиатуры и мыши (для напоминания о перерыве).</summary>
    public static TimeSpan IdleTime()
    {
        var info = new NativeMethods.LastInputInfo { Size = (uint)Marshal.SizeOf<NativeMethods.LastInputInfo>() };
        if (!NativeMethods.GetLastInputInfo(ref info))
        {
            return TimeSpan.Zero;
        }

        var idleMs = unchecked((uint)Environment.TickCount - info.Time);
        return TimeSpan.FromMilliseconds(idleMs);
    }

    /// <summary>Имя процесса с окном в фокусе (для истории использования).</summary>
    public static string? ForegroundProcessName()
    {
        var window = NativeMethods.GetForegroundWindow();
        if (window == IntPtr.Zero)
        {
            return null;
        }

        _ = NativeMethods.GetWindowThreadProcessId(window, out var pid);
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById((int)pid);
            return process.ProcessName;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    public void Dispose() => _temperature.Dispose();
}
