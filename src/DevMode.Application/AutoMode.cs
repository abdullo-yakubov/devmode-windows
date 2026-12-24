using DevMode.Domain;

namespace DevMode.Application;

/// <summary>Что авто-режиму сделать на этом шаге.</summary>
public abstract record AutoModeAction
{
    public sealed record Nothing : AutoModeAction;

    public sealed record Start(Profile Profile) : AutoModeAction;

    public sealed record Stop(string Reason) : AutoModeAction;
}

/// <summary>
/// Авто-режим: открыл VS Code — DevMode включился сам, закрыл и прошло 2 минуты — выключился.
/// Чистая логика без Windows: агент раз в несколько секунд передаёт сюда список процессов.
///
/// Правила безопасности:
///   - авто-режим никогда не выключает режим, который ты включил вручную;
///   - пауза 2 минуты защищает от «мигания», если ты перезапускаешь VS Code;
///   - если ты выключил авто-режим вручную (`devmode off`), он не включится снова,
///     пока программа-триггер не будет закрыта и открыта заново.
/// </summary>
public sealed class AutoModeDecider(TimeProvider clock)
{
    public static readonly TimeSpan StopGrace = TimeSpan.FromMinutes(2);

    private DateTimeOffset? _triggerLastSeen;
    private string? _suppressedProfile;

    public AutoModeAction Next(IReadOnlyList<ProcessSnapshot> processes, IReadOnlyList<Profile> profiles, JournalSession? active)
    {
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentNullException.ThrowIfNull(profiles);

        var running = new HashSet<string>(processes.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
        var triggered = profiles.FirstOrDefault(p => p.AutoStartOn.Count > 0 &&
            ActionPlanner.ToSet(p.AutoStartOn).Overlaps(running));
        var now = clock.GetUtcNow();

        if (triggered is not null)
        {
            _triggerLastSeen = now;
        }
        else
        {
            _suppressedProfile = null; // триггер закрыт: следующее открытие снова включит режим
        }

        if (active is null)
        {
            return triggered is not null && !string.Equals(triggered.Id, _suppressedProfile, StringComparison.Ordinal)
                ? new AutoModeAction.Start(triggered)
                : new AutoModeAction.Nothing();
        }

        if (!active.IsAutoMode)
        {
            return new AutoModeAction.Nothing(); // ручной режим и режим от батареи не трогаем
        }

        if (triggered is null && _triggerLastSeen is { } seen && now - seen >= StopGrace)
        {
            _triggerLastSeen = null;
            return new AutoModeAction.Stop("программы-триггеры закрыты дольше 2 минут");
        }

        return new AutoModeAction.Nothing();
    }

    /// <summary>Вызывается, когда ты выключил авто-режим вручную.</summary>
    public void SuppressUntilTriggerRestarts(string profileId) => _suppressedProfile = profileId;
}
