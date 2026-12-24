using DevMode.Domain;

namespace DevMode.Application;

/// <summary>Источник снимков процессов (в Windows — реальный, в тестах — фейковый).</summary>
public interface IProcessSource
{
    /// <summary>Снимок процессов. С <paramref name="measureCpu"/> считает загрузку CPU каждого процесса (занимает ~0,5 с).</summary>
    IReadOnlyList<ProcessSnapshot> GetProcesses(bool measureCpu = false);

    /// <summary>Время запуска процесса или null, если процесс уже завершился.</summary>
    DateTimeOffset? GetStartTime(int pid);
}

/// <summary>Действия над процессами. Метода Kill нет намеренно.</summary>
public interface IProcessController
{
    /// <summary>Приостанавливает процесс и сбрасывает его рабочий набор памяти.</summary>
    void Suspend(int pid);

    void Resume(int pid);

    string GetPriority(int pid);

    /// <summary>Включает режим эффективности и EcoQoS.</summary>
    void Throttle(int pid);

    void Unthrottle(int pid, string originalPriority);

    /// <summary>
    /// Сжимает рабочий набор: Windows выносит редко нужные страницы процесса из оперативной памяти.
    /// Процесс продолжает работать, нужные страницы вернутся сами. False — нет доступа.
    /// </summary>
    bool Trim(int pid);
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

/// <summary>Службы Windows. Тип запуска не меняется: только остановка на время режима.</summary>
public interface IServiceManager
{
    /// <summary>Запущен ли DevMode с правами администратора.</summary>
    bool IsElevated { get; }

    ServiceRunState GetState(string serviceName);

    void Stop(string serviceName, TimeSpan timeout);

    void Start(string serviceName, TimeSpan timeout);
}

/// <summary>Автозагрузка: тот же механизм StartupApproved, что у диспетчера задач.</summary>
public interface IStartupManager
{
    IReadOnlyList<StartupEntry> List();

    void SetEnabled(StartupEntry entry, bool enabled);
}

/// <summary>Запуск команды в Job Object с ограничениями (аналог cgroups).</summary>
public interface IJobRunner
{
    int Run(JobLimits limits, string fileName, IReadOnlyList<string> arguments);
}

/// <param name="CpuPercent">Потолок процессора для всей группы процессов, 1–100.</param>
/// <param name="MemoryMegabytes">Жёсткий лимит памяти группы (null — без лимита).</param>
public sealed record JobLimits(int? CpuPercent, int? MemoryMegabytes);

/// <summary>Системные метрики для отчёта «до и после».</summary>
public interface ISystemMetrics
{
    MemoryStatus GetMemoryStatus();

    /// <summary>Мгновенный снимок. Загрузка CPU считается между соседними вызовами.</summary>
    MetricsSample Sample();
}

public sealed record MemoryStatus(long TotalBytes, long AvailableBytes)
{
    public double UsedPercent => TotalBytes == 0 ? 0 : 100d * (TotalBytes - AvailableBytes) / TotalBytes;

    public double AvailablePercent => 100 - UsedPercent;
}

/// <param name="AvailableBytes">Доступная физическая память.</param>
/// <param name="TotalBytes">Вся физическая память.</param>
/// <param name="CommitBytes">Выделенная память (commit charge).</param>
/// <param name="CpuPercent">Загрузка процессора с прошлого снимка, 0–100.</param>
/// <param name="ProcessCount">Число процессов.</param>
public sealed record MetricsSample(long AvailableBytes, long TotalBytes, long CommitBytes, double CpuPercent, int ProcessCount);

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

/// <summary>
/// История использования программ: когда окно было в фокусе последний раз и как часто
/// ты переключаешься на программу в каждом профиле. Это «память» умного алгоритма.
/// </summary>
public interface IUsageHistory
{
    AppUsage? Get(string processName);

    void RecordForeground(string processName, string? activeProfileId, DateTimeOffset at);
}

/// <summary>Заголовки окон редакторов кода (VS Code, Visual Studio, Rider) — по ним узнаём проект.</summary>
public interface IWindowTitles
{
    IReadOnlyList<string> GetEditorTitles();
}

/// <summary>Состояние питания ноутбука.</summary>
public interface IPowerSource
{
    PowerStatus GetStatus();
}

/// <param name="Line">От сети ли работает ноутбук.</param>
/// <param name="BatteryPercent">Заряд в процентах или null, если Windows его не знает.</param>
public sealed record PowerStatus(PowerLine Line, int? BatteryPercent);

public enum PowerLine
{
    /// <summary>Неизвестно или батареи нет (настольный компьютер): режим от батареи ничего не делает.</summary>
    Unknown,
    Charger,
    Battery,
}
