using DevMode.Domain;

namespace DevMode.Application;

/// <summary>Источник снимков процессов (в Windows — реальный, в тестах — фейковый).</summary>
public interface IProcessSource
{
    IReadOnlyList<ProcessSnapshot> GetProcesses();

    /// <summary>Время запуска процесса или null, если процесс уже завершился.</summary>
    DateTimeOffset? GetStartTime(int pid);
}

/// <summary>Действия над процессами. Метода Kill нет намеренно.</summary>
public interface IProcessController
{
    /// <summary>Приостанавливает процесс и сбрасывает его рабочий набор памяти.</summary>
    void Suspend(int pid);

    void Resume(int pid);

    /// <summary>Включает режим эффективности. Возвращает прежний класс приоритета.</summary>
    string Throttle(int pid);

    void Unthrottle(int pid, string originalPriority);
}

/// <summary>Схемы электропитания.</summary>
public interface IPowerManager
{
    Guid GetActiveScheme();

    void SetActiveScheme(Guid scheme);

    /// <summary>
    /// Создаёт (или обновляет) схему «DevMode» на основе текущей с заданным
    /// максимальным состоянием процессора и возвращает её GUID.
    /// </summary>
    Guid EnsureDevModeScheme(Guid baseScheme, int maxProcessorStatePercent);
}

/// <summary>Системные метрики для отчёта «до и после».</summary>
public interface ISystemMetrics
{
    MemoryStatus GetMemoryStatus();
}

public sealed record MemoryStatus(long TotalBytes, long AvailableBytes)
{
    public double UsedPercent => TotalBytes == 0 ? 0 : 100d * (TotalBytes - AvailableBytes) / TotalBytes;
}

/// <summary>Хранилище журнала изменений.</summary>
public interface IJournalStore
{
    JournalSession? Load();

    void Save(JournalSession session);

    void Clear();
}

/// <summary>Хранилище профилей.</summary>
public interface IProfileStore
{
    IReadOnlyList<Profile> GetAll();

    Profile? Find(string id);
}
