using System.Runtime.Versioning;
using DevMode.Application;
using DevMode.Infrastructure.Windows;

namespace DevMode.Agent;

/// <summary>
/// При старте агента: если остался незакрытый журнал (агент упал или ноутбук
/// перезагрузился в режиме), откатываем его. Так режим никогда не «застревает».
/// При штатной остановке агента будим всё, что он усыпил.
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
            if (host.Modes.Active is { } remaining)
            {
                LogRecoveryIncomplete(session.ProfileId, restored, remaining.Entries.Count);
            }
            else
            {
                LogRecovered(session.ProfileId, restored);
            }
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        host.Modes.Rollback();
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Найден незакрытый режим {Profile}, восстановлено изменений: {Count}")]
    private partial void LogRecovered(string profile, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Не удалось полностью восстановить режим {Profile}: восстановлено {Restored}, осталось {Remaining}")]
    private partial void LogRecoveryIncomplete(string profile, int restored, int remaining);
}

/// <summary>Отвечает трею и консоли через именованный канал (только для текущего пользователя).</summary>
[SupportedOSPlatform("windows")]
public sealed partial class PipeServerService(AgentRequestHandler handler, ILogger<PipeServerService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await AgentPipe.ServeOnceAsync(handler.Handle, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (IOException ex)
            {
                LogPipeError(ex.Message); // клиент отключился посреди ответа — просто ждём следующего
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Канал: {Message}")]
    private partial void LogPipeError(string message);
}

/// <summary>
/// Главный цикл агента раз в 5 секунд:
///   1. запоминает, какая программа в фокусе (память умного алгоритма);
///   2. авто-режим: VS Code открыт — включить профиль, закрыт 2 минуты — выключить;
///   3. сторож памяти в духе earlyoom: предупреждает, ничего не убивает;
///   4. перегрев (если ноутбук отдаёт температуру);
///   5. напоминание о перерыве.
/// Каждое уведомление можно выключить в настройках.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class MonitorService(
    DevModeHost host,
    AutoModeDecider autoMode,
    AgentEvents events,
    TimeProvider clock,
    ILogger<MonitorService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private readonly BreakReminder _break = new(clock);
    private bool _lowMemoryWarned;
    private bool _hotWarned;
    private string? _lastSettingsError;
    private string? _lastAutoStopError;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                Tick();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                LogTickFailed(ex.Message); // один неудачный шаг не должен останавливать агент
            }
        }
    }

    private void Tick()
    {
        var settings = host.Settings.Load();
        if (host.Settings.LastLoadError is { } settingsError)
        {
            if (!string.Equals(settingsError, _lastSettingsError, StringComparison.Ordinal))
            {
                LogSettingsLoadFailed(settingsError);
                events.Publish(settingsError);
                _lastSettingsError = settingsError;
            }
        }
        else
        {
            _lastSettingsError = null;
        }

        var active = host.Modes.Active;

        if (DevModeHost.ForegroundProcessName() is { } foreground)
        {
            host.History.RecordForeground(foreground, active?.ProfileId, clock.GetUtcNow());
        }

        if (settings.AutoModeEnabled)
        {
            RunAutoMode(settings, active);
        }

        CheckMemory(settings);
        CheckTemperature(settings);

        if (settings.NotifyBreak && _break.Tick(DevModeHost.IdleTime(), TimeSpan.FromMinutes(settings.BreakAfterMinutes)))
        {
            events.Publish($"Ты работаешь уже {settings.BreakAfterMinutes / 60d:0.#} ч без перерыва. Встань, разомнись 5–10 минут.");
        }
    }

    private void RunAutoMode(DevModeSettings settings, Domain.JournalSession? active)
    {
        var action = autoMode.Next(host.Processes.GetProcesses(), host.Profiles.GetAll(), active);
        switch (action)
        {
            case AutoModeAction.Start start:
                var result = host.Modes.Apply(start.Profile, autoStarted: true);
                LogAutoStarted(start.Profile.Id);
                if (settings.NotifyAutoMode)
                {
                    events.Publish($"Авто-режим: включён «{start.Profile.DisplayName}», освобождено ~{result.FreedBytes / 1024 / 1024} МБ.");
                }

                break;

            case AutoModeAction.Stop stop:
                host.Modes.Rollback();
                if (host.Modes.Active is { } remaining)
                {
                    var errorKey = $"{remaining.ProfileId}:{remaining.Entries.Count}";
                    if (!string.Equals(errorKey, _lastAutoStopError, StringComparison.Ordinal))
                    {
                        LogAutoStopIncomplete(stop.Reason, remaining.Entries.Count);
                        events.Publish($"Авто-режим не удалось полностью выключить. Осталось восстановить изменений: {remaining.Entries.Count}.");
                        _lastAutoStopError = errorKey;
                    }

                    break;
                }

                _lastAutoStopError = null;
                LogAutoStopped(stop.Reason);
                if (settings.NotifyAutoMode)
                {
                    events.Publish($"Авто-режим выключен: {stop.Reason}.");
                }

                break;
        }
    }

    private void CheckMemory(DevModeSettings settings)
    {
        var memory = host.Metrics.GetMemoryStatus();
        if (memory.AvailablePercent < AgentRequestHandler.LowMemoryAvailablePercent && !_lowMemoryWarned)
        {
            _lowMemoryWarned = true;
            if (settings.NotifyLowMemory)
            {
                var top = host.Processes.GetProcesses()
                    .Where(p => p.SessionId != 0)
                    .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(g => (g.Key, Mb: g.Sum(p => p.PrivateBytes) / 1024 / 1024))
                    .OrderByDescending(g => g.Mb)
                    .Take(3)
                    .Select(g => $"{g.Key} ({g.Mb} МБ)");
                events.Publish($"Осталось {memory.AvailablePercent:F0}% памяти. Больше всего занимают: {string.Join(", ", top)}.");
            }
        }
        else if (memory.AvailablePercent >= AgentRequestHandler.LowMemoryAvailablePercent + 5)
        {
            _lowMemoryWarned = false; // гистерезис: не спамим одним и тем же
        }
    }

    private void CheckTemperature(DevModeSettings settings)
    {
        if (host.Temperature.ReadCelsius() is not { } celsius)
        {
            return;
        }

        if (celsius >= AgentRequestHandler.HotCelsius && !_hotWarned)
        {
            _hotWarned = true;
            if (settings.NotifyOverheat)
            {
                events.Publish($"Ноутбук нагрелся до {celsius:F0} °C. Включи профиль «Тихий» или проверь, чтобы вентиляция не была закрыта.");
            }
        }
        else if (celsius < AgentRequestHandler.HotCelsius - 10)
        {
            _hotWarned = false;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Авто-режим: включён {Profile}")]
    private partial void LogAutoStarted(string profile);

    [LoggerMessage(Level = LogLevel.Information, Message = "Авто-режим: выключен, {Reason}")]
    private partial void LogAutoStopped(string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Авто-режим не удалось выключить ({Reason}), осталось восстановить изменений: {Remaining}")]
    private partial void LogAutoStopIncomplete(string reason, int remaining);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Шаг мониторинга не выполнен: {Message}")]
    private partial void LogTickFailed(string message);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Настройки не загружены: {Message}")]
    private partial void LogSettingsLoadFailed(string message);
}
