namespace DevMode.Domain;

/// <summary>
/// Профиль — аналог systemd target: описывает желаемое состояние системы.
/// Хранится в JSON-файле в папке profiles.
/// </summary>
public sealed class Profile
{
    /// <summary>Короткое имя для командной строки: dev, study, quiet.</summary>
    public required string Id { get; init; }

    public required string DisplayName { get; init; }

    public string? Description { get; init; }

    /// <summary>Белый список: эти программы и все их дочерние процессы не трогаем.</summary>
    public IReadOnlyList<string> Allow { get; init; } = [];

    /// <summary>Эти программы приостанавливаем, даже если они не в фоне.</summary>
    public IReadOnlyList<string> Suspend { get; init; } = [];

    /// <summary>Эти программы только ограничиваем (EcoQoS), но не усыпляем.</summary>
    public IReadOnlyList<string> Throttle { get; init; } = [];

    /// <summary>Что делать с остальными фоновыми программами пользователя.</summary>
    public ProcessActionKind DefaultAction { get; init; } = ProcessActionKind.Throttle;

    /// <summary>
    /// Процессы меньше этого размера не трогаем: выигрыш копеечный, а риск есть.
    /// </summary>
    public int MinimumMegabytesToSuspend { get; init; } = 50;

    public PowerSettings? Power { get; init; }
}

/// <summary>Настройки питания профиля (аналог tuned / power-profiles-daemon).</summary>
public sealed class PowerSettings
{
    /// <summary>
    /// Максимальное состояние процессора в процентах. 99 обычно отключает Turbo Boost
    /// и заметно снижает нагрев ценой небольшой потери скорости.
    /// </summary>
    public int? MaxProcessorStatePercent { get; init; }
}
