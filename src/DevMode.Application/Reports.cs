using System.Globalization;
using System.Text;
using DevMode.Domain;

namespace DevMode.Application;

/// <summary>Хранилище статистики сессий (для отчёта за день).</summary>
public interface IStatsStore
{
    void Append(SessionStat stat);

    IReadOnlyList<SessionStat> Load();
}

/// <summary>Средние значения метрик за серию замеров.</summary>
public sealed record MetricsAverage(double AvailableMb, double CommitMb, double CpuPercent, double ProcessCount, int Samples)
{
    public static MetricsAverage From(IReadOnlyList<MetricsSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Count == 0)
        {
            return new MetricsAverage(0, 0, 0, 0, 0);
        }

        return new MetricsAverage(
            samples.Average(s => s.AvailableBytes) / 1024 / 1024,
            samples.Average(s => s.CommitBytes) / 1024 / 1024,
            samples.Average(s => s.CpuPercent),
            samples.Average(s => s.ProcessCount),
            samples.Count);
    }
}

/// <summary>Отчёты в Markdown: замер «до/после» и итог за день.</summary>
public static class ReportBuilder
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static string Measurement(string profileName, MetricsAverage before, MetricsAverage after, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var sb = new StringBuilder();
        sb.AppendLine(Ru, $"# Замер DevMode: {profileName}");
        sb.AppendLine();
        sb.AppendLine(Ru, $"{at.ToLocalTime():dd.MM.yyyy HH:mm}, по {before.Samples} замеров до и после.");
        sb.AppendLine();
        sb.AppendLine("| Показатель | До | После | Разница |");
        sb.AppendLine("| --- | --- | --- | --- |");
        Row(sb, "Свободная память, МБ", before.AvailableMb, after.AvailableMb, "N0");
        Row(sb, "Выделенная память, МБ", before.CommitMb, after.CommitMb, "N0");
        Row(sb, "Загрузка CPU, %", before.CpuPercent, after.CpuPercent, "N1");
        Row(sb, "Процессов (не цель)", before.ProcessCount, after.ProcessCount, "N0");
        sb.AppendLine();

        var freed = after.AvailableMb - before.AvailableMb;
        sb.AppendLine(freed >= 100
            ? string.Create(Ru, $"Итог: режим освободил около {freed:N0} МБ памяти.")
            : "Итог: заметной разницы по памяти нет. Возможно, лишних программ сейчас просто не запущено.");
        return sb.ToString();
    }

    public static string Daily(IReadOnlyList<SessionStat> stats, DateOnly day, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(stats);
        ArgumentNullException.ThrowIfNull(zone);

        var today = stats
            .Where(s => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(s.StartedAt, zone).DateTime) == day)
            .OrderBy(s => s.StartedAt)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine(Ru, $"# DevMode за {day.ToString("d MMMM yyyy", Ru)}");
        sb.AppendLine();
        if (today.Count == 0)
        {
            sb.AppendLine("Режим сегодня не включался.");
            return sb.ToString();
        }

        var totalTime = TimeSpan.FromTicks(today.Sum(s => s.Duration.Ticks));
        var maxFreed = today.Max(s => s.FreedBytes) / 1024d / 1024d;
        sb.AppendLine(Ru, $"Сессий: {today.Count}, в режиме: {Hours(totalTime)}, освобождалось до {maxFreed:N0} МБ памяти.");
        sb.AppendLine();
        sb.AppendLine("| Время | Профиль | Длительность | Освобождено, МБ | Усыплено | Кто включил |");
        sb.AppendLine("| --- | --- | --- | --- | --- | --- |");
        foreach (var s in today)
        {
            var start = TimeZoneInfo.ConvertTime(s.StartedAt, zone);
            sb.AppendLine(Ru,
                $"| {start:HH:mm} | {s.ProfileId}{(s.ProjectName is { } project ? $" · {project}" : string.Empty)} | {Hours(s.Duration)} | {s.FreedBytes / 1024d / 1024d:N0} | {s.SuspendedCount} | {Who(s)} |");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Отчёт за день простым текстом — для Telegram: таблицы Markdown там не показываются.
    /// </summary>
    public static string DailyText(IReadOnlyList<SessionStat> stats, DateOnly day, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(stats);
        ArgumentNullException.ThrowIfNull(zone);

        var today = stats
            .Where(s => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(s.StartedAt, zone).DateTime) == day)
            .OrderBy(s => s.StartedAt)
            .ToList();

        var sb = new StringBuilder();
        sb.AppendLine(Ru, $"DevMode за {day.ToString("d MMMM", Ru)}");
        if (today.Count == 0)
        {
            sb.Append("Режим сегодня не включался.");
            return sb.ToString();
        }

        var totalTime = TimeSpan.FromTicks(today.Sum(s => s.Duration.Ticks));
        var maxFreed = today.Max(s => s.FreedBytes) / 1024d / 1024d;
        sb.AppendLine(Ru, $"Сессий: {today.Count}, в режиме {Hours(totalTime)}, освобождалось до {maxFreed:N0} МБ.");
        foreach (var s in today)
        {
            var start = TimeZoneInfo.ConvertTime(s.StartedAt, zone);
            var project = s.ProjectName is { } name ? $" · {name}" : string.Empty;
            sb.AppendLine(Ru, $"• {start:HH:mm} {s.ProfileId}{project}, {Hours(s.Duration)}, {s.FreedBytes / 1024d / 1024d:N0} МБ, {Who(s)}");
        }

        return sb.ToString().TrimEnd();
    }

    private static string Who(SessionStat s) => s.StartReason switch
    {
        SessionStartReason.Battery => "от батареи",
        _ when s.AutoStarted => "авто",
        _ => "вручную",
    };

    private static void Row(StringBuilder sb, string name, double before, double after, string format) =>
        sb.AppendLine(Ru, $"| {name} | {before.ToString(format, Ru)} | {after.ToString(format, Ru)} | {(after - before).ToString("+0.#;-0.#;0", Ru)} |");

    private static string Hours(TimeSpan span) =>
        span.TotalHours >= 1 ? string.Create(Ru, $"{(int)span.TotalHours} ч {span.Minutes} мин") : string.Create(Ru, $"{span.Minutes} мин");
}
