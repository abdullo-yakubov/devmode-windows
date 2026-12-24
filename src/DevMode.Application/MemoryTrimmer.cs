using DevMode.Domain;

namespace DevMode.Application;

/// <summary>Итог «Освободить память сейчас».</summary>
/// <param name="Trimmed">Сколько процессов сжато.</param>
/// <param name="Skipped">Сколько не дали доступа (обычно процессы администратора).</param>
/// <param name="AvailableBytesBefore">Свободная память до.</param>
/// <param name="AvailableBytesAfter">Свободная память после.</param>
public sealed record TrimResult(int Trimmed, int Skipped, long AvailableBytesBefore, long AvailableBytesAfter)
{
    public long FreedBytes => Math.Max(0, AvailableBytesAfter - AvailableBytesBefore);
}

/// <summary>
/// «Освободить память сейчас»: одним нажатием сжимает рабочие наборы фоновых программ
/// (EmptyWorkingSet). Ничего не усыпляет и не закрывает, поэтому и откатывать нечего:
/// программа, к которой ты вернёшься, сама подтянет нужные страницы.
///
/// Не трогает: системные процессы и службы, окно в фокусе с его деревом, белый список
/// профиля (VS Code, терминал) — им подкачка страниц мешала бы работать, и мелочь до 30 МБ.
/// Честно: эффект временный. Это быстрая помощь, когда память кончилась, а не замена режиму.
/// </summary>
public sealed class MemoryTrimmer(IProcessSource processes, IProcessController controller, ISystemMetrics metrics)
{
    public const int MinimumMegabytes = 30;

    /// <summary>Кого сожмёт (без изменений в системе) — для --dry-run.</summary>
    public IReadOnlyList<ProcessSnapshot> Plan(Profile? keepFor = null) => Select(processes.GetProcesses(), keepFor);

    public TrimResult TrimNow(Profile? keepFor = null)
    {
        var before = metrics.GetMemoryStatus().AvailableBytes;
        var trimmed = 0;
        var skipped = 0;
        foreach (var process in Select(processes.GetProcesses(), keepFor))
        {
            if (controller.Trim(process.Pid))
            {
                trimmed++;
            }
            else
            {
                skipped++;
            }
        }

        return new TrimResult(trimmed, skipped, before, metrics.GetMemoryStatus().AvailableBytes);
    }

    public static IReadOnlyList<ProcessSnapshot> Select(IReadOnlyList<ProcessSnapshot> processes, Profile? keepFor)
    {
        ArgumentNullException.ThrowIfNull(processes);
        var allow = ActionPlanner.ToSet(keepFor?.Allow ?? []);
        var keep = ActionPlanner.CollectTree(processes,
            processes.Where(p => p.HasForegroundWindow || allow.Contains(p.Name)).Select(p => p.Pid));

        return processes
            .Where(p => p.SessionId != 0
                        && !ProtectedProcesses.Contains(p.Name)
                        && !keep.Contains(p.Pid)
                        && p.PrivateMegabytes >= MinimumMegabytes)
            .OrderByDescending(p => p.PrivateBytes)
            .ToList();
    }
}
