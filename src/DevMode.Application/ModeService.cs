using DevMode.Domain;

namespace DevMode.Application;

/// <summary>Результат включения режима.</summary>
public sealed record ApplyResult(int Suspended, int Throttled, int Failed, IReadOnlyList<string> Errors);

/// <summary>
/// Включает и выключает режимы. Правило: сначала запись в журнал, потом действие.
/// </summary>
public sealed class ModeService(
    IProcessSource processSource,
    IProcessController processController,
    IPowerManager powerManager,
    IJournalStore journalStore,
    TimeProvider clock)
{
    private readonly ActionPlanner _planner = new();

    public bool IsActive => journalStore.Load() is not null;

    public IReadOnlyList<PlannedProcessAction> Preview(Profile profile) =>
        _planner.Plan(processSource.GetProcesses(), profile);

    public ApplyResult Apply(Profile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (journalStore.Load() is { } existing)
        {
            throw new InvalidOperationException(
                $"Режим «{existing.ProfileId}» уже включён. Сначала выполните `devmode off`.");
        }

        var session = new JournalSession { ProfileId = profile.Id, StartedAt = clock.GetUtcNow() };
        journalStore.Save(session); // пустая сессия = «режим начат», важно для отката после сбоя

        var errors = new List<string>();
        int suspended = 0, throttled = 0;

        ApplyPower(profile, session, errors);

        foreach (var action in Preview(profile).Where(a => a.Kind != ProcessActionKind.Keep))
        {
            var startTime = processSource.GetStartTime(action.Process.Pid);
            if (startTime is null)
            {
                continue; // процесс уже завершился
            }

            try
            {
                if (action.Kind == ProcessActionKind.Suspend)
                {
                    Record(session, ChangeKind.ProcessSuspended, action.Process, startTime, null);
                    processController.Suspend(action.Process.Pid);
                    suspended++;
                }
                else
                {
                    // Исходный приоритет узнаём только при изменении, поэтому пишем
                    // запись, затем дополняем её значением.
                    var entry = Record(session, ChangeKind.ProcessThrottled, action.Process, startTime, "Normal");
                    var original = processController.Throttle(action.Process.Pid);
                    session.Entries[^1] = entry with { OriginalValue = original };
                    journalStore.Save(session);
                    throttled++;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                // Нет доступа (защищённый процесс) или процесс завершился — пропускаем.
                session.Entries.RemoveAt(session.Entries.Count - 1);
                journalStore.Save(session);
                errors.Add($"{action.Process.Name} ({action.Process.Pid}): {ex.Message}");
            }
        }

        return new ApplyResult(suspended, throttled, errors.Count, errors);
    }

    /// <summary>Откатывает всё в обратном порядке, как стек. Безопасно вызывать повторно.</summary>
    public int Rollback()
    {
        var session = journalStore.Load();
        if (session is null)
        {
            return 0;
        }

        var restored = 0;
        for (var i = session.Entries.Count - 1; i >= 0; i--)
        {
            if (TryRestore(session.Entries[i]))
            {
                restored++;
            }
        }

        journalStore.Clear();
        return restored;
    }

    private void ApplyPower(Profile profile, JournalSession session, List<string> errors)
    {
        if (profile.Power?.MaxProcessorStatePercent is not { } maxState)
        {
            return;
        }

        try
        {
            var original = powerManager.GetActiveScheme();
            var devScheme = powerManager.EnsureDevModeScheme(original, maxState);
            session.Entries.Add(new JournalEntry(
                ChangeKind.PowerSchemeChanged, devScheme.ToString(), "Схема питания DevMode", null,
                original.ToString(), clock.GetUtcNow()));
            journalStore.Save(session);
            powerManager.SetActiveScheme(devScheme);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            errors.Add($"Питание: {ex.Message}");
        }
    }

    private bool TryRestore(JournalEntry entry)
    {
        try
        {
            switch (entry.Kind)
            {
                case ChangeKind.PowerSchemeChanged when Guid.TryParse(entry.OriginalValue, out var scheme):
                    powerManager.SetActiveScheme(scheme);
                    return true;

                case ChangeKind.ProcessSuspended when IsSameProcess(entry, out var pid):
                    processController.Resume(pid);
                    return true;

                case ChangeKind.ProcessThrottled when IsSameProcess(entry, out var pid):
                    processController.Unthrottle(pid, entry.OriginalValue ?? "Normal");
                    return true;

                default:
                    return false; // процесс уже завершился или PID занят другим процессом
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private bool IsSameProcess(JournalEntry entry, out int pid)
    {
        if (!int.TryParse(entry.Target, out pid))
        {
            return false;
        }

        var startTime = processSource.GetStartTime(pid);
        return startTime is not null && startTime == entry.ProcessStartTime;
    }

    private JournalEntry Record(JournalSession session, ChangeKind kind, ProcessSnapshot process, DateTimeOffset? startTime, string? original)
    {
        var entry = new JournalEntry(kind, process.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture),
            process.Name, startTime, original, clock.GetUtcNow());
        session.Entries.Add(entry);
        journalStore.Save(session);
        return entry;
    }
}
