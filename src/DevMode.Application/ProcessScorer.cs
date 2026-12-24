using DevMode.Domain;

namespace DevMode.Application;

/// <summary>
/// Умный алгоритм оценки процесса. Отвечает на вопрос «сколько пользы даст усыпление
/// и насколько эта программа тебе сейчас нужна».
///
/// Аналогия: уборка рабочего стола. Большая папка, которую ты не открывал два часа, —
/// первый кандидат убрать в шкаф. Маленькая записка, к которой ты тянешься каждые
/// пять минут, остаётся на столе, даже если она занимает место.
///
///   польза  = 0,5 × память + 0,2 × процессор + 0,3 × давность
///   оценка  = польза × (1 − привычка)
///
/// Привычка учится сама: агент запоминает, на какие программы ты переключаешься
/// в каждом профиле. Открыл Telegram в режиме «Разработка» пять раз — алгоритм
/// перестаёт его усыплять, даже если он большой.
/// </summary>
public sealed class ProcessScorer(TimeProvider clock)
{
    public const double MemoryWeight = 0.5;
    public const double CpuWeight = 0.2;
    public const double IdleWeight = 0.3;

    private const double FullMemoryMegabytes = 500;
    private const double FullCpuPercent = 10;
    private const int FullHabitSwitches = 5;
    private static readonly TimeSpan FreshUse = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FullIdle = TimeSpan.FromHours(2);

    public ProcessScore Score(ProcessSnapshot process, AppUsage? usage, string profileId)
    {
        ArgumentNullException.ThrowIfNull(process);

        var memory = Clamp(process.PrivateMegabytes / FullMemoryMegabytes);
        var cpu = Clamp(process.CpuPercent / FullCpuPercent);
        var idle = IdleScore(usage);
        var habit = HabitScore(usage, profileId);

        var benefit = (MemoryWeight * memory) + (CpuWeight * cpu) + (IdleWeight * idle);
        var total = Math.Round(benefit * (1 - habit), 3);
        return new ProcessScore(Math.Round(memory, 3), Math.Round(cpu, 3), Math.Round(idle, 3), Math.Round(habit, 3), total);
    }

    private double IdleScore(AppUsage? usage)
    {
        if (usage is null)
        {
            return 1; // ни разу не видели в фокусе: чисто фоновая программа
        }

        var idle = clock.GetUtcNow() - usage.LastForeground;
        if (idle <= FreshUse)
        {
            return 0;
        }

        return Clamp((idle - FreshUse) / (FullIdle - FreshUse));
    }

    private static double HabitScore(AppUsage? usage, string profileId) =>
        usage is not null && usage.SwitchesByProfile.TryGetValue(profileId, out var switches)
            ? Clamp((double)switches / FullHabitSwitches)
            : 0;

    private static double Clamp(double value) => Math.Clamp(value, 0, 1);
}
