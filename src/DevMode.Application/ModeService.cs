using System.ComponentModel;
using System.Globalization;
using DevMode.Domain;

namespace DevMode.Application;

/// <summary>Результат включения режима.</summary>
public sealed record ApplyResult(
    int Suspended,
    int Throttled,
    int ServicesStopped,
    int Failed,
    long AvailableBytesBefore,
    long AvailableBytesAfter,
    IReadOnlyList<string> Errors)
{
    public long FreedBytes => Math.Max(0, AvailableBytesAfter - AvailableBytesBefore);
}

/// <summary>Зависимости ModeService одним объектом, чтобы конструктор не разрастался.</summary>
public sealed record ModeDependencies(
    IProcessSource Processes,
    IProcessController Controller,
    IPowerManager Power,
    IServiceManager Services,
    ISystemMetrics Metrics,
    IJournalStore Journal,
    IStatsStore Stats,
    IUsageHistory History,
    TimeProvider Clock)
{
    /// <summary>Заголовки окон редакторов для профилей под проект. Null — проекты не определяются.</summary>
    public IWindowTitles? Windows { get; init; }
}

/// <summary>
/// Включает и выключает режимы. Главное правило: сначала запись в журнал, потом действие.
/// </summary>
public sealed class ModeService
{
    private static readonly TimeSpan ServiceTimeout = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(2);

    private readonly ModeDependencies _d;
    private readonly ActionPlanner _planner;
    private readonly Lock _gate = new();

    public ModeService(ModeDependencies dependencies)
    {
        _d = dependencies ?? throw new ArgumentNullException(nameof(dependencies));
        _planner = new ActionPlanner(new ProcessScorer(_d.Clock), _d.History);
    }

    /// <summary>Пауза после изменений, чтобы Windows пересчитала память. В тестах — ноль.</summary>
    public TimeSpan Settle { get; init; } = SettleDelay;

    /// <summary>Включена ли настройка `projects` (читается при каждом включении режима).</summary>
    public Func<bool> ProjectProfilesEnabled { get; init; } = static () => false;

    public JournalSession? Active => _d.Journal.Load();

    /// <summary>Проект, который сейчас открыт в редакторе, если для него есть правила в профиле.</summary>
    public ProjectRule? DetectProject(Profile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Projects.Count == 0 || _d.Windows is null || !ProjectProfilesEnabled())
        {
            return null;
        }

        return ProjectDetector.Detect(profile.Projects, _d.Windows.GetEditorTitles());
    }

    /// <summary>Профиль, который реально применится: с правилами открытого проекта поверх.</summary>
    public Profile Resolve(Profile profile) => DetectProject(profile) is { } project ? profile.WithProject(project) : profile;

    public IReadOnlyList<PlannedProcessAction> Preview(Profile profile, bool measureCpu = true) =>
        _planner.Plan(_d.Processes.GetProcesses(measureCpu), Resolve(profile));

    public ApplyResult Apply(Profile profile, bool autoStarted = false) =>
        Apply(profile, autoStarted ? SessionStartReason.AutoMode : SessionStartReason.Manual);

    public ApplyResult Apply(Profile profile, SessionStartReason reason)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var project = DetectProject(profile);
        var effective = project is null ? profile : profile.WithProject(project);
        lock (_gate)
        {
            if (_d.Journal.Load() is { } existing)
            {
                throw new InvalidOperationException(
                    $"Режим «{existing.ProfileId}» уже включён. Сначала выполните `devmode off`.");
            }

            var before = _d.Metrics.GetMemoryStatus().AvailableBytes;
            var session = new JournalSession
            {
                SessionId = Guid.NewGuid(),
                ProfileId = profile.Id,
                StartedAt = _d.Clock.GetUtcNow(),
                AutoStarted = reason != SessionStartReason.Manual,
                StartReason = reason,
                ProjectName = project?.Name,
                AvailableBytesBefore = before,
            };
            _d.Journal.Save(session); // пустая сессия = «режим начат», важно для отката после сбоя

            var errors = new List<string>();
            ApplyPower(effective, session, errors);
            var services = ApplyServices(effective, session, errors);
            var (suspended, throttled) = ApplyProcesses(effective, session, errors);

            if (Settle > TimeSpan.Zero)
            {
                Thread.Sleep(Settle);
            }

            session.AvailableBytesAfter = _d.Metrics.GetMemoryStatus().AvailableBytes;
            session.SuspendedCount = suspended;
            _d.Journal.Save(session);

            return new ApplyResult(suspended, throttled, services, errors.Count, before, session.AvailableBytesAfter, errors);
        }
    }

    /// <summary>Откатывает всё в обратном порядке, как стек. Безопасно вызывать повторно.</summary>
    public int Rollback()
    {
        lock (_gate)
        {
            var session = _d.Journal.Load();
            if (session is null)
            {
                return 0;
            }

            var restored = 0;
            for (var i = session.Entries.Count - 1; i >= 0; i--)
            {
                var result = TryRestore(session.Entries[i]);
                if (result == RestoreResult.Retry)
                {
                    continue;
                }

                session.Entries.RemoveAt(i);
                _d.Journal.Save(session);
                if (result == RestoreResult.Restored)
                {
                    restored++;
                }
            }

            if (session.Entries.Count > 0)
            {
                return restored;
            }

            _d.Stats.Append(new SessionStat(
                session.ProfileId,
                session.StartedAt,
                _d.Clock.GetUtcNow(),
                Math.Max(0, session.AvailableBytesAfter - session.AvailableBytesBefore),
                session.SuspendedCount,
                session.AutoStarted)
            {
                SessionId = session.SessionId,
                StartReason = session.StartReason,
                ProjectName = session.ProjectName,
            });
            _d.Journal.Clear();
            return restored;
        }
    }

    private void ApplyPower(Profile profile, JournalSession session, List<string> errors)
    {
        if (profile.Power?.MaxProcessorStatePercent is not { } maxState)
        {
            return;
        }

        try
        {
            var original = _d.Power.GetActiveScheme();
            var devScheme = _d.Power.EnsureDevModeScheme(original, maxState);
            Add(session, new JournalEntry(ChangeKind.PowerSchemeChanged, devScheme.ToString(), "Схема питания DevMode",
                null, original.ToString(), _d.Clock.GetUtcNow()));
            _d.Power.SetActiveScheme(devScheme);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            errors.Add($"Питание: {ex.Message}");
        }
    }

    private int ApplyServices(Profile profile, JournalSession session, List<string> errors)
    {
        if (profile.StopServices.Count == 0)
        {
            return 0;
        }

        if (!_d.Services.IsElevated)
        {
            errors.Add("Службы пропущены: нужен запуск от имени администратора.");
            return 0;
        }

        var stopped = 0;
        foreach (var name in profile.StopServices)
        {
            if (ProtectedServices.Contains(name))
            {
                errors.Add($"Служба {name} защищена и не будет остановлена.");
                continue;
            }

            if (_d.Services.GetState(name) != ServiceRunState.Running)
            {
                continue;
            }

            try
            {
                Add(session, new JournalEntry(ChangeKind.ServiceStopped, name, name, null, null, _d.Clock.GetUtcNow()));
                _d.Services.Stop(name, ServiceTimeout);
                stopped++;
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                errors.Add($"Служба {name}: {ex.Message}");
            }
        }

        return stopped;
    }

    private (int Suspended, int Throttled) ApplyProcesses(Profile profile, JournalSession session, List<string> errors)
    {
        int suspended = 0, throttled = 0;
        foreach (var action in _planner.Plan(_d.Processes.GetProcesses(measureCpu: true), profile).Where(a => a.Kind != ProcessActionKind.Keep))
        {
            var startTime = _d.Processes.GetStartTime(action.Process.Pid);
            if (startTime is null)
            {
                continue; // процесс уже завершился
            }

            var pid = action.Process.Pid.ToString(CultureInfo.InvariantCulture);
            var journaled = false;
            try
            {
                if (action.Kind == ProcessActionKind.Suspend)
                {
                    Add(session, new JournalEntry(ChangeKind.ProcessSuspended, pid, action.Process.Name, startTime, null, _d.Clock.GetUtcNow()));
                    journaled = true;
                    _d.Controller.Suspend(action.Process.Pid);
                    suspended++;
                }
                else
                {
                    var original = _d.Controller.GetPriority(action.Process.Pid);
                    Add(session, new JournalEntry(ChangeKind.ProcessThrottled, pid, action.Process.Name, startTime, original, _d.Clock.GetUtcNow()));
                    journaled = true;
                    _d.Controller.Throttle(action.Process.Pid);
                    throttled++;
                }
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                // Suspend reverts its own partial work; throttle may have changed priority before failing.
                if (journaled && action.Kind == ProcessActionKind.Suspend)
                {
                    RemoveLast(session);
                }

                errors.Add($"{action.Process.Name} ({pid}): {ex.Message}");
            }
        }

        return (suspended, throttled);
    }

    private RestoreResult TryRestore(JournalEntry entry)
    {
        try
        {
            switch (entry.Kind)
            {
                case ChangeKind.PowerSchemeChanged when Guid.TryParse(entry.OriginalValue, out var scheme):
                    _d.Power.SetActiveScheme(scheme);
                    return RestoreResult.Restored;

                case ChangeKind.ServiceStopped:
                    var serviceState = _d.Services.GetState(entry.Target);
                    if (serviceState == ServiceRunState.Running)
                    {
                        return RestoreResult.Restored;
                    }

                    if (serviceState == ServiceRunState.NotFound)
                    {
                        return RestoreResult.Obsolete;
                    }

                    _d.Services.Start(entry.Target, ServiceTimeout);
                    return RestoreResult.Restored;

                case ChangeKind.ProcessSuspended:
                    if (!IsSameProcess(entry, out var pidToResume))
                    {
                        return RestoreResult.Obsolete;
                    }

                    _d.Controller.Resume(pidToResume);
                    return RestoreResult.Restored;

                case ChangeKind.ProcessThrottled:
                    if (!IsSameProcess(entry, out var pidToUnthrottle))
                    {
                        return RestoreResult.Obsolete;
                    }

                    _d.Controller.Unthrottle(pidToUnthrottle, entry.OriginalValue ?? "Normal");
                    return RestoreResult.Restored;

                default:
                    return RestoreResult.Retry;
            }
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return RestoreResult.Retry;
        }
    }

    private enum RestoreResult
    {
        Restored,
        Obsolete,
        Retry,
    }

    /// <summary>PID в Windows переиспользуются, поэтому сверяем ещё и время запуска.</summary>
    private bool IsSameProcess(JournalEntry entry, out int pid)
    {
        if (!int.TryParse(entry.Target, NumberStyles.Integer, CultureInfo.InvariantCulture, out pid))
        {
            return false;
        }

        var startTime = _d.Processes.GetStartTime(pid);
        return startTime is not null && startTime == entry.ProcessStartTime;
    }

    private JournalEntry Add(JournalSession session, JournalEntry entry)
    {
        session.Entries.Add(entry);
        _d.Journal.Save(session);
        return entry;
    }

    private void RemoveLast(JournalSession session)
    {
        if (session.Entries.Count > 0)
        {
            session.Entries.RemoveAt(session.Entries.Count - 1);
            _d.Journal.Save(session);
        }
    }

    private static bool IsExpected(Exception ex) =>
        ex is InvalidOperationException or UnauthorizedAccessException or Win32Exception or ArgumentException or TimeoutException;
}
