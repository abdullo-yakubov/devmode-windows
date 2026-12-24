namespace DevMode.Domain;

/// <summary>
/// Снимок одного процесса. Только данные, без доступа к Windows:
/// поэтому правила можно тестировать на любой ОС.
/// </summary>
/// <param name="Pid">Идентификатор процесса.</param>
/// <param name="ParentPid">Идентификатор родителя (0, если неизвестен).</param>
/// <param name="Name">Имя без расширения, например "Code" или "Telegram".</param>
/// <param name="PrivateBytes">Приватная память процесса в байтах.</param>
/// <param name="SessionId">Сессия Windows: 0 — системные службы.</param>
/// <param name="HasForegroundWindow">Окно процесса сейчас в фокусе.</param>
/// <param name="CpuPercent">Загрузка процессора этим процессом (0, если не измерялась).</param>
public sealed record ProcessSnapshot(
    int Pid,
    int ParentPid,
    string Name,
    long PrivateBytes,
    int SessionId,
    bool HasForegroundWindow = false,
    double CpuPercent = 0)
{
    public double PrivateMegabytes => PrivateBytes / 1024d / 1024d;
}

/// <summary>Что DevMode может сделать с процессом. Завершения здесь нет специально.</summary>
public enum ProcessActionKind
{
    /// <summary>Ничего не делать.</summary>
    Keep,

    /// <summary>Низкий приоритет + EcoQoS (режим эффективности).</summary>
    Throttle,

    /// <summary>Приостановить все потоки и сбросить рабочий набор памяти.</summary>
    Suspend,
}

/// <summary>Почему принято решение — показывается пользователю и пишется в журнал.</summary>
public enum DecisionReason
{
    ProtectedBySystemList,
    SystemSession,
    InProfileAllowList,
    ChildOfAllowedProcess,
    ForegroundWindow,
    ExplicitProfileRule,
    DefaultForBackground,
    BelowMemoryThreshold,
    SmartScore,
}

/// <summary>Одно запланированное действие над процессом.</summary>
/// <param name="Score">Оценка умного алгоритма, если решение принимал он.</param>
public sealed record PlannedProcessAction(
    ProcessSnapshot Process,
    ProcessActionKind Kind,
    DecisionReason Reason,
    ProcessScore? Score = null);

/// <summary>
/// Разбор оценки процесса: из чего сложилось решение. Все части от 0 до 1.
/// </summary>
/// <param name="Memory">Сколько памяти можно вернуть (500 МБ и больше = 1).</param>
/// <param name="Cpu">Насколько процесс грузит процессор в фоне (10% и больше = 1).</param>
/// <param name="Idle">Как давно ты не открывал эту программу (2 часа и больше или ни разу = 1).</param>
/// <param name="Habit">Как часто ты открываешь её в этом профиле (5 раз и больше = 1, значит нужна).</param>
/// <param name="Total">Итог: польза от усыпления с поправкой на привычку.</param>
public sealed record ProcessScore(double Memory, double Cpu, double Idle, double Habit, double Total);

/// <summary>Сколько и когда программа была в фокусе.</summary>
/// <param name="LastForeground">Последний раз окно программы было активным.</param>
/// <param name="SwitchesByProfile">Сколько раз ты переключался на неё в каждом профиле ("" — без профиля).</param>
public sealed record AppUsage(DateTimeOffset LastForeground, IReadOnlyDictionary<string, int> SwitchesByProfile);
