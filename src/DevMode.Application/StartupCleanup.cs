using System.Text.Json;
using System.Text.Json.Serialization;
using DevMode.Domain;

namespace DevMode.Application;

/// <summary>Совет по одной программе в автозагрузке.</summary>
public enum StartupVerdict
{
    /// <summary>Нужна системе или железу (звук, тачпад, защитник): не трогать.</summary>
    Keep,

    /// <summary>Можно не запускать с Windows: открывай вручную, когда нужна.</summary>
    Suggest,

    /// <summary>DevMode не знает эту программу: решай сам.</summary>
    Unknown,
}

public sealed record StartupAdvice(StartupEntry Entry, StartupVerdict Verdict, string Reason);

/// <summary>
/// Чистка автозагрузки: подсказывает, что можно не запускать вместе с Windows.
/// Только советует — выключает лишь команда `devmode startup clean`, и всё возвращается `devmode startup undo`.
/// </summary>
public static class StartupAdvisor
{
    private static readonly (string Keyword, StartupVerdict Verdict, string Reason)[] Rules =
    [
        ("SecurityHealth", StartupVerdict.Keep, "значок «Безопасность Windows»"),
        ("Defender", StartupVerdict.Keep, "антивирус"),
        ("Realtek", StartupVerdict.Keep, "драйвер звука"),
        ("RtkAud", StartupVerdict.Keep, "драйвер звука"),
        ("Synaptics", StartupVerdict.Keep, "драйвер тачпада"),
        ("SynTP", StartupVerdict.Keep, "драйвер тачпада"),
        ("ETDCtrl", StartupVerdict.Keep, "драйвер тачпада"),
        ("IgfxTray", StartupVerdict.Keep, "драйвер видеокарты Intel"),
        ("HotKey", StartupVerdict.Keep, "клавиши ноутбука (яркость, звук)"),
        ("Docker Desktop", StartupVerdict.Suggest, "Docker и WSL забирают 2–4 ГБ памяти: запускай, когда нужен Docker"),
        ("Teams", StartupVerdict.Suggest, "мессенджер: держит в памяти 300–600 МБ"),
        ("Discord", StartupVerdict.Suggest, "мессенджер: открывай, когда нужен"),
        ("Telegram", StartupVerdict.Suggest, "мессенджер: открывай, когда нужен"),
        ("Skype", StartupVerdict.Suggest, "мессенджер: открывай, когда нужен"),
        ("Zoom", StartupVerdict.Suggest, "видеосвязь: нужна только на звонках"),
        ("Spotify", StartupVerdict.Suggest, "музыка: открывай, когда слушаешь"),
        ("Steam", StartupVerdict.Suggest, "игровой магазин: висит в фоне и обновляется"),
        ("EpicGames", StartupVerdict.Suggest, "игровой магазин: висит в фоне и обновляется"),
        ("MicrosoftEdgeAutoLaunch", StartupVerdict.Suggest, "Edge заранее запускается в фоне"),
        ("OneDrive", StartupVerdict.Suggest, "синхронизация файлов: выключай, если не пользуешься постоянно"),
        ("Adobe", StartupVerdict.Suggest, "проверка обновлений Adobe"),
        ("CCleaner", StartupVerdict.Suggest, "свои «оптимизаторы» в автозагрузке не нужны"),
        ("uTorrent", StartupVerdict.Suggest, "торрент-клиент: открывай, когда качаешь"),
        ("Opera Browser Assistant", StartupVerdict.Suggest, "помощник браузера, не нужен"),
    ];

    public static IReadOnlyList<StartupAdvice> Advise(IReadOnlyList<StartupEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return entries
            .Select(entry =>
            {
                var rule = Rules.FirstOrDefault(r =>
                    entry.Name.Contains(r.Keyword, StringComparison.OrdinalIgnoreCase) ||
                    entry.Command.Contains(r.Keyword, StringComparison.OrdinalIgnoreCase));
                return rule.Keyword is null
                    ? new StartupAdvice(entry, StartupVerdict.Unknown, "неизвестная программа: смотри сам")
                    : new StartupAdvice(entry, rule.Verdict, rule.Reason);
            })
            .OrderBy(a => a.Verdict switch { StartupVerdict.Suggest => 0, StartupVerdict.Unknown => 1, _ => 2 })
            .ThenBy(a => a.Entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}

/// <summary>Журнал чистки автозагрузки: что выключил DevMode, чтобы `undo` вернул ровно это.</summary>
public interface IStartupChangeLog
{
    IReadOnlyList<StartupEntry> Load();

    void Save(IReadOnlyList<StartupEntry> disabledByDevMode);
}

public sealed record StartupCleanResult(IReadOnlyList<StartupAdvice> Disabled, IReadOnlyList<string> Skipped);

/// <summary>Выключает предложенные программы и умеет вернуть их. Журнал пишется ДО изменения.</summary>
public sealed class StartupCleaner(IStartupManager startup, IStartupChangeLog log, bool isElevated)
{
    public StartupCleanResult Clean(bool dryRun)
    {
        var candidates = StartupAdvisor.Advise(startup.List())
            .Where(a => a.Verdict == StartupVerdict.Suggest && a.Entry.Enabled)
            .ToList();

        var disabled = new List<StartupAdvice>();
        var skipped = new List<string>();
        var logged = log.Load().ToList();
        foreach (var advice in candidates)
        {
            if (advice.Entry.Location == StartupLocation.LocalMachineRun && !isElevated)
            {
                skipped.Add($"{advice.Entry.Name}: программа для всех пользователей, нужен запуск от администратора");
                continue;
            }

            if (!dryRun)
            {
                logged.Add(advice.Entry with { Enabled = true });
                log.Save(logged); // сначала журнал, потом изменение
                startup.SetEnabled(advice.Entry, enabled: false);
            }

            disabled.Add(advice);
        }

        return new StartupCleanResult(disabled, skipped);
    }

    /// <returns>Сколько программ снова включено.</returns>
    public int Undo()
    {
        var logged = log.Load().ToList();
        var current = startup.List();
        var restored = 0;
        for (var i = logged.Count - 1; i >= 0; i--)
        {
            var entry = logged[i];
            var now = current.FirstOrDefault(e => e.Location == entry.Location &&
                string.Equals(e.Name, entry.Name, StringComparison.OrdinalIgnoreCase));
            if (now is { Enabled: false })
            {
                startup.SetEnabled(now, enabled: true);
                restored++;
            }

            logged.RemoveAt(i);
            log.Save(logged);
        }

        return restored;
    }
}

/// <summary>Журнал чистки в файле startup-changes.json.</summary>
public sealed class FileStartupChangeLog(string path) : IStartupChangeLog
{
    public IReadOnlyList<StartupEntry> Load()
    {
        if (!File.Exists(path))
        {
            return [];
        }

        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize(stream, StartupLogJsonContext.Default.ListStartupEntry) ?? [];
    }

    public void Save(IReadOnlyList<StartupEntry> disabledByDevMode)
    {
        if (disabledByDevMode.Count == 0)
        {
            File.Delete(path);
            return;
        }

        AtomicFile.Write(path, s => JsonSerializer.Serialize(s, disabledByDevMode.ToList(), StartupLogJsonContext.Default.ListStartupEntry));
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(List<StartupEntry>))]
internal sealed partial class StartupLogJsonContext : JsonSerializerContext;
