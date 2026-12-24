namespace DevMode.Domain;

/// <summary>
/// Профиль — аналог systemd target: описывает желаемое состояние системы.
/// Хранится в JSON-файле в папке profiles.
/// </summary>
public sealed class Profile
{
    private IReadOnlyList<string> _allow = [];
    private IReadOnlyList<string> _suspend = [];
    private IReadOnlyList<string> _throttle = [];
    private IReadOnlyList<string> _stopServices = [];
    private IReadOnlyList<string> _autoStartOn = [];

    /// <summary>Короткое имя для командной строки: dev, study, quiet.</summary>
    public required string Id { get; init; }

    public required string DisplayName { get; init; }

    public string? Description { get; init; }

    /// <summary>Белый список: эти программы и все их дочерние процессы не трогаем.</summary>
    public IReadOnlyList<string> Allow
    {
        get => _allow;
        init => _allow = value ?? [];
    }

    /// <summary>Эти программы приостанавливаем, даже если они не в фоне.</summary>
    public IReadOnlyList<string> Suspend
    {
        get => _suspend;
        init => _suspend = value ?? [];
    }

    /// <summary>Эти программы только ограничиваем (EcoQoS), но не усыпляем.</summary>
    public IReadOnlyList<string> Throttle
    {
        get => _throttle;
        init => _throttle = value ?? [];
    }

    /// <summary>Что делать с остальными фоновыми программами пользователя.</summary>
    public ProcessActionKind DefaultAction { get; init; } = ProcessActionKind.Throttle;

    /// <summary>
    /// Процессы меньше этого размера не трогаем: выигрыш копеечный, а риск есть.
    /// </summary>
    public int MinimumMegabytesToSuspend { get; init; } = 50;

    /// <summary>
    /// Умный режим: программы, не упомянутые в профиле, оценивает алгоритм
    /// (память, процессор, давность использования, твои привычки) вместо <see cref="DefaultAction"/>.
    /// </summary>
    public bool Smart { get; init; }

    /// <summary>Оценка от этого значения и выше — усыпить.</summary>
    public double SuspendScore { get; init; } = 0.6;

    /// <summary>Оценка от этого значения и выше — ограничить.</summary>
    public double ThrottleScore { get; init; } = 0.25;

    /// <summary>
    /// Службы, которые останавливаются на время режима (нужны права администратора).
    /// Защищённые службы из <see cref="ProtectedServices"/> пропускаются всегда.
    /// </summary>
    public IReadOnlyList<string> StopServices
    {
        get => _stopServices;
        init => _stopServices = value ?? [];
    }

    /// <summary>
    /// Авто-режим: если запущена любая из этих программ, агент включает профиль сам,
    /// а когда все они закрыты дольше 2 минут — выключает. Пример: ["Code"].
    /// </summary>
    public IReadOnlyList<string> AutoStartOn
    {
        get => _autoStartOn;
        init => _autoStartOn = value ?? [];
    }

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
