using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DevMode.Application;

/// <summary>Замер памяти: сколько занято и какие программы съели больше всего (в МБ).</summary>
public sealed record MemorySample(DateTimeOffset At, double UsedPercent, Dictionary<string, long> TopMegabytes);

/// <summary>История замеров для графика за неделю (агент пишет замер раз в 10 минут).</summary>
public interface IMemoryHistoryStore
{
    void Append(MemorySample sample);

    IReadOnlyList<MemorySample> Load();
}

/// <summary>Хранит замеры за последние 8 дней в memory-history.json (около 1200 строк).</summary>
public sealed class JsonMemoryHistoryStore(string path, TimeProvider clock) : IMemoryHistoryStore
{
    public static readonly TimeSpan Keep = TimeSpan.FromDays(8);
    private readonly Lock _gate = new();

    public void Append(MemorySample sample)
    {
        lock (_gate)
        {
            var cutoff = clock.GetUtcNow() - Keep;
            var list = Load().Where(s => s.At >= cutoff).Append(sample).ToList();
            AtomicFile.Write(path, s => JsonSerializer.Serialize(s, list, MemoryHistoryJsonContext.Default.ListMemorySample));
        }
    }

    public IReadOnlyList<MemorySample> Load()
    {
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize(stream, MemoryHistoryJsonContext.Default.ListMemorySample) ?? [];
        }
        catch (JsonException)
        {
            return []; // повреждённая история не должна ломать агент: начнём заново
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(List<MemorySample>))]
internal sealed partial class MemoryHistoryJsonContext : JsonSerializerContext;

/// <summary>Один день на графике.</summary>
/// <param name="Day">Дата.</param>
/// <param name="AverageUsedPercent">Средняя занятость памяти (null — замеров не было, ноутбук был выключен).</param>
/// <param name="PeakUsedPercent">Максимум за день.</param>
/// <param name="TopApp">Главный «пожиратель» дня.</param>
/// <param name="TopAppMegabytes">Сколько он занимал в среднем.</param>
public sealed record MemoryDay(DateOnly Day, double? AverageUsedPercent, double? PeakUsedPercent, string? TopApp, long TopAppMegabytes);

public sealed record WeeklyMemory(IReadOnlyList<MemoryDay> Days, IReadOnlyList<(string App, long AverageMegabytes)> TopApps);

/// <summary>График памяти за 7 дней: средняя и пиковая занятость по дням и главные «пожиратели».</summary>
public static class WeeklyMemoryReport
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    public static WeeklyMemory Build(IReadOnlyList<MemorySample> samples, DateOnly lastDay, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(zone);

        var firstDay = lastDay.AddDays(-6);
        var inWeek = samples
            .Select(s => (Sample: s, Day: DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(s.At, zone).DateTime)))
            .Where(x => x.Day >= firstDay && x.Day <= lastDay)
            .ToList();

        var days = new List<MemoryDay>();
        for (var day = firstDay; day <= lastDay; day = day.AddDays(1))
        {
            var current = day;
            var ofDay = inWeek.Where(x => x.Day == current).Select(x => x.Sample).ToList();
            if (ofDay.Count == 0)
            {
                days.Add(new MemoryDay(day, null, null, null, 0));
                continue;
            }

            var top = AverageByApp(ofDay).FirstOrDefault();
            days.Add(new MemoryDay(day, ofDay.Average(s => s.UsedPercent), ofDay.Max(s => s.UsedPercent), top.App, top.AverageMegabytes));
        }

        return new WeeklyMemory(days, AverageByApp(inWeek.Select(x => x.Sample).ToList()).Take(5).ToList());
    }

    /// <summary>Средний размер программы по всем замерам (замер без программы считается как 0 МБ).</summary>
    private static List<(string App, long AverageMegabytes)> AverageByApp(List<MemorySample> samples) =>
        samples.Count == 0
            ? []
            : samples
                .SelectMany(s => s.TopMegabytes)
                .GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => (App: g.Key, AverageMegabytes: g.Sum(kv => kv.Value) / samples.Count))
                .OrderByDescending(x => x.AverageMegabytes)
                .ToList();

    /// <summary>Текстовый график для консоли и Telegram.</summary>
    public static string Text(WeeklyMemory week)
    {
        ArgumentNullException.ThrowIfNull(week);
        var sb = new StringBuilder();
        sb.AppendLine("Память за неделю (средняя занятость, пик):");
        foreach (var d in week.Days)
        {
            var label = d.Day.ToString("ddd dd.MM", Ru);
            if (d.AverageUsedPercent is not { } avg)
            {
                sb.AppendLine(Ru, $"{label}  нет замеров");
                continue;
            }

            var bar = new string('█', (int)Math.Round(avg / 10)).PadRight(10, '░');
            var top = d.TopApp is null ? string.Empty : $", больше всех: {d.TopApp} ~{d.TopAppMegabytes:N0} МБ";
            sb.AppendLine(Ru, $"{label}  {bar} {avg:N0}% (пик {d.PeakUsedPercent:N0}%){top}");
        }

        if (week.TopApps.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Главные пожиратели за неделю (в среднем):");
            foreach (var (app, mb) in week.TopApps)
            {
                sb.AppendLine(Ru, $"• {app} — {mb:N0} МБ");
            }
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>График в SVG: открывается в любом браузере, его можно вставить в README или портфолио.</summary>
    public static string Svg(WeeklyMemory week)
    {
        ArgumentNullException.ThrowIfNull(week);
        const int Width = 720, Height = 360, Left = 50, Top = 40, ChartHeight = 220, BarWidth = 60, Gap = 32;
        var sb = new StringBuilder();
        sb.AppendLine(Ru, $"""<svg xmlns="http://www.w3.org/2000/svg" width="{Width}" height="{Height}" viewBox="0 0 {Width} {Height}" font-family="Segoe UI, sans-serif">""");
        sb.AppendLine("""<rect width="100%" height="100%" fill="#ffffff"/>""");
        sb.AppendLine("""<text x="50" y="24" font-size="16" font-weight="600" fill="#1f2937">DevMode: память за неделю</text>""");
        foreach (var level in new[] { 0, 50, 100 })
        {
            var y = Top + ChartHeight - (ChartHeight * level / 100);
            sb.AppendLine(Ru, $"""<line x1="{Left}" y1="{y}" x2="{Width - 20}" y2="{y}" stroke="#e5e7eb"/><text x="{Left - 8}" y="{y + 4}" font-size="11" text-anchor="end" fill="#6b7280">{level}%</text>""");
        }

        for (var i = 0; i < week.Days.Count; i++)
        {
            var d = week.Days[i];
            var x = Left + 16 + (i * (BarWidth + Gap));
            var label = WebUtility.HtmlEncode(d.Day.ToString("ddd dd.MM", Ru));
            sb.AppendLine(Ru, $"""<text x="{x + (BarWidth / 2)}" y="{Top + ChartHeight + 18}" font-size="11" text-anchor="middle" fill="#374151">{label}</text>""");
            if (d.AverageUsedPercent is not { } avg)
            {
                continue;
            }

            var peak = d.PeakUsedPercent ?? avg;
            var peakHeight = ChartHeight * peak / 100;
            var avgHeight = ChartHeight * avg / 100;
            var color = avg >= 85 ? "#dc2626" : avg >= 70 ? "#f59e0b" : "#2563eb";
            sb.AppendLine(Ru, $"""<rect x="{x}" y="{Top + ChartHeight - peakHeight:F0}" width="{BarWidth}" height="{peakHeight:F0}" fill="{color}" opacity="0.25"/>""");
            sb.AppendLine(Ru, $"""<rect x="{x}" y="{Top + ChartHeight - avgHeight:F0}" width="{BarWidth}" height="{avgHeight:F0}" fill="{color}"/>""");
            sb.AppendLine(Ru, $"""<text x="{x + (BarWidth / 2)}" y="{Top + ChartHeight - avgHeight - 6:F0}" font-size="11" text-anchor="middle" fill="#111827">{avg:N0}%</text>""");
        }

        var legendY = Top + ChartHeight + 44;
        var topText = week.TopApps.Count == 0
            ? "Замеров пока нет: агент пишет их раз в 10 минут."
            : "Главные пожиратели: " + string.Join(", ", week.TopApps.Select(t => string.Create(Ru, $"{t.App} {t.AverageMegabytes:N0} МБ")));
        sb.AppendLine(Ru, $"""<text x="{Left}" y="{legendY}" font-size="12" fill="#374151">{WebUtility.HtmlEncode(topText)}</text>""");
        sb.AppendLine(Ru, $"""<text x="{Left}" y="{legendY + 20}" font-size="11" fill="#6b7280">Тёмный столбец — средняя занятость за день, светлый — пик.</text>""");
        sb.AppendLine("</svg>");
        return sb.ToString();
    }

    /// <summary>Замер для истории: топ-5 программ по памяти (процессы одной программы складываются).</summary>
    public static MemorySample Sample(IReadOnlyList<Domain.ProcessSnapshot> processes, MemoryStatus memory, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentNullException.ThrowIfNull(memory);
        var top = processes
            .Where(p => p.SessionId != 0)
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Mb: g.Sum(p => p.PrivateBytes) / 1024 / 1024))
            .OrderByDescending(g => g.Mb)
            .Take(5)
            .ToDictionary(g => g.Name, g => g.Mb, StringComparer.OrdinalIgnoreCase);
        return new MemorySample(at, Math.Round(memory.UsedPercent, 1), top);
    }
}
