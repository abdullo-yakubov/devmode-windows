namespace DevMode.Domain;

/// <summary>Тип изменения в системе, которое нужно уметь откатить.</summary>
public enum ChangeKind
{
    ProcessSuspended,
    ProcessThrottled,
    PowerSchemeChanged,
    ServiceStopped,
}

/// <summary>
/// Запись журнала. Пишется ДО изменения (write-ahead log), поэтому после сбоя
/// или перезагрузки DevMode всегда знает, что вернуть.
/// </summary>
/// <param name="Kind">Что изменили.</param>
/// <param name="Target">Кого: PID процесса или GUID схемы питания.</param>
/// <param name="TargetName">Понятное имя для отчёта.</param>
/// <param name="ProcessStartTime">
/// Время запуска процесса. PID в Windows переиспользуются, поэтому при откате
/// сверяем и PID, и время старта, чтобы не «разбудить» чужой процесс.
/// </param>
/// <param name="OriginalValue">Исходное значение (приоритет, GUID прежней схемы питания).</param>
public sealed record JournalEntry(
    ChangeKind Kind,
    string Target,
    string TargetName,
    DateTimeOffset? ProcessStartTime,
    string? OriginalValue,
    DateTimeOffset RecordedAt);

/// <summary>Кто включил режим.</summary>
public enum SessionStartReason
{
    /// <summary>Ты сам: командой, из трея или горячей клавишей.</summary>
    Manual,

    /// <summary>Авто-режим: открылась программа-триггер (VS Code).</summary>
    AutoMode,

    /// <summary>Режим от батареи: ноутбук отключили от зарядки.</summary>
    Battery,
}

/// <summary>Сессия режима: какой профиль включён и что изменено.</summary>
public sealed class JournalSession
{
    public Guid SessionId { get; init; }

    public required string ProfileId { get; init; }

    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Режим включил авто-режим агента, а не ты: тогда агент может и выключить его сам.</summary>
    public bool AutoStarted { get; init; }

    /// <summary>Причина включения. В старых журналах её нет: тогда это ручной режим или авто-режим по <see cref="AutoStarted"/>.</summary>
    public SessionStartReason StartReason { get; init; }

    /// <summary>Проект, правила которого добавились к профилю (например, FAIZA), или null.</summary>
    public string? ProjectName { get; init; }

    /// <summary>Режим включил авто-режим (VS Code), и только он может выключить его сам.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsAutoMode => AutoStarted && StartReason != SessionStartReason.Battery;

    /// <summary>Режим включился, потому что ноутбук работает от батареи.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsBattery => StartReason == SessionStartReason.Battery;

    /// <summary>Свободная память до включения режима — для отчёта об экономии.</summary>
    public long AvailableBytesBefore { get; set; }

    /// <summary>Свободная память сразу после включения режима.</summary>
    public long AvailableBytesAfter { get; set; }

    public int SuspendedCount { get; set; }

    public List<JournalEntry> Entries { get; init; } = [];
}

/// <summary>Итог одной сессии режима — строка в статистике для отчёта за день.</summary>
/// <param name="ProfileId">Какой профиль был включён.</param>
/// <param name="StartedAt">Когда включили.</param>
/// <param name="EndedAt">Когда выключили.</param>
/// <param name="FreedBytes">Сколько памяти освободилось при включении.</param>
/// <param name="SuspendedCount">Сколько процессов спало.</param>
/// <param name="AutoStarted">Включил ли режим авто-режим.</param>
public sealed record SessionStat(
    string ProfileId,
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    long FreedBytes,
    int SuspendedCount,
    bool AutoStarted)
{
    public Guid SessionId { get; init; }

    public SessionStartReason StartReason { get; init; }

    public string? ProjectName { get; init; }

    public TimeSpan Duration => EndedAt - StartedAt;
}
