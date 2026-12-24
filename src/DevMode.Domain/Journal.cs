namespace DevMode.Domain;

/// <summary>Тип изменения в системе, которое нужно уметь откатить.</summary>
public enum ChangeKind
{
    ProcessSuspended,
    ProcessThrottled,
    PowerSchemeChanged,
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

/// <summary>Сессия режима: какой профиль включён и что изменено.</summary>
public sealed class JournalSession
{
    public required string ProfileId { get; init; }

    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.UtcNow;

    public List<JournalEntry> Entries { get; init; } = [];
}
