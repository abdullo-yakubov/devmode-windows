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

        if (_suppressedProfile is not null && !profiles.Any(p =>
                string.Equals(p.Id, _suppressedProfile, StringComparison.Ordinal) && p.AutoStartOn.Count > 0 &&
                ActionPlanner.ToSet(p.AutoStartOn).Overlaps(running)))
        {
            _suppressedProfile = null; // его триггер закрыт: следующее открытие снова включит режим
        }

        if (active is null)
        {
            if (triggered is null || string.Equals(triggered.Id, _suppressedProfile, StringComparison.Ordinal))
            {
                return new AutoModeAction.Nothing();
            }

            _triggerLastSeen = now;
            return new AutoModeAction.Start(triggered);
        }

        if (!active.IsAutoMode)
        {
            return new AutoModeAction.Nothing(); // ручной режим и режим от батареи не трогаем
        }

        // Смотрим триггер именно включённого профиля: если «Созвон» включился от Zoom,
        // открытый VS Code (триггер «Разработки») не должен держать его включённым.
        var own = profiles.FirstOrDefault(p => string.Equals(p.Id, active.ProfileId, StringComparison.Ordinal));
        if (own is not null && own.AutoStartOn.Count > 0 && ActionPlanner.ToSet(own.AutoStartOn).Overlaps(running))
        {
            _triggerLastSeen = now;
            return new AutoModeAction.Nothing();
        }

        _triggerLastSeen ??= now; // агент перезапустился посреди авто-режима: отсчёт с этого момента
        if (now - _triggerLastSeen >= StopGrace)
        {
            _triggerLastSeen = null;
            return new AutoModeAction.Stop("программы-триггеры закрыты дольше 2 минут");
        }

        return new AutoModeAction.Nothing();
    }

    /// <summary>Вызывается, когда ты выключил авто-режим вручную.</summary>
    public void SuppressUntilTriggerRestarts(string profileId) => _suppressedProfile = profileId;
}
