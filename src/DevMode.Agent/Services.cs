using System.Runtime.Versioning;
using DevMode.Infrastructure.Windows;

namespace DevMode.Agent;

/// <summary>
/// При старте агента: если остался незакрытый журнал (агент упал или ноутбук
/// перезагрузился в режиме), откатываем его. Так режим никогда не «застревает».
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class CrashRecoveryService(DevModeHost host, ILogger<CrashRecoveryService> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var session = host.Journal.Load();
        if (session is not null)
        {
            var restored = host.Modes.Rollback();
            LogRecovered(session.ProfileId, restored);
        }

        return Task.CompletedTask;
    }

    /// <summary>При штатной остановке агента будим всё, что он усыпил.</summary>
    public Task StopAsync(CancellationToken cancellationToken)
    {
        host.Modes.Rollback();
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Найден незакрытый режим {Profile}, восстановлено изменений: {Count}")]
    private partial void LogRecovered(string profile, int count);
}

/// <summary>
/// Сторож памяти в духе earlyoom: раз в несколько секунд смотрит, сколько памяти
/// осталось. Ничего не убивает — только предупреждает (в версии 0.2 — уведомлением в трее).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class MemoryWatchdog(DevModeHost host, ILogger<MemoryWatchdog> logger) : BackgroundService
{
    private const double WarningAvailablePercent = 15;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        var warned = false;

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var memory = host.Metrics.GetMemoryStatus();
            var availablePercent = 100 - memory.UsedPercent;

            if (availablePercent < WarningAvailablePercent && !warned)
            {
                var top = host.Processes.GetProcesses()
                    .Where(p => p.SessionId != 0)
                    .OrderByDescending(p => p.PrivateBytes)
                    .Take(3)
                    .Select(p => $"{p.Name} ({p.PrivateMegabytes:F0} МБ)");
                LogLowMemory(availablePercent, string.Join(", ", top));
                warned = true;
            }
            else if (availablePercent >= WarningAvailablePercent + 5)
            {
                warned = false; // гистерезис: не спамим предупреждениями
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Свободно {Percent:F0}% памяти. Больше всего занимают: {Top}")]
    private partial void LogLowMemory(double percent, string top);
}
