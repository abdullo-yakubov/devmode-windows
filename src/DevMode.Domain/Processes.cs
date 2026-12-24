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
public sealed record ProcessSnapshot(
    int Pid,
    int ParentPid,
    string Name,
    long PrivateBytes,
    int SessionId,
    bool HasForegroundWindow = false)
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
}

/// <summary>Одно запланированное действие над процессом.</summary>
public sealed record PlannedProcessAction(ProcessSnapshot Process, ProcessActionKind Kind, DecisionReason Reason);
