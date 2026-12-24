using System.Text.Json;
using System.Text.Json.Serialization;
using DevMode.Domain;

namespace DevMode.Application;

/// <summary>
/// Контекст сериализации для Native AOT: без рефлексии, быстро и мало памяти.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(Profile))]
[JsonSerializable(typeof(JournalSession))]
[JsonSerializable(typeof(List<SessionStat>))]
[JsonSerializable(typeof(Dictionary<string, UsageRecord>))]
public sealed partial class DevModeJsonContext : JsonSerializerContext;

/// <summary>
/// Протокол агента: компактный JSON в одну строку. Отдельный контекст без отступов,
/// потому что в Windows перевод строки — "\r\n", и отформатированный JSON разорвал бы строку.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false)]
[JsonSerializable(typeof(AgentRequest))]
[JsonSerializable(typeof(AgentResponse))]
public sealed partial class AgentJsonContext : JsonSerializerContext;

/// <summary>Атомарная запись файла: временный файл + переименование. Сбой не оставит битый JSON.</summary>
internal static class AtomicFile
{
    public static void Write(string path, Action<Stream> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
        {
            write(stream);
        }

        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>Профили из папки с JSON-файлами.</summary>
public sealed class JsonProfileStore(string directory) : IProfileStore
{
    public IReadOnlyList<Profile> GetAll()
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        return Directory.EnumerateFiles(directory, "*.json")
            .Select(Load)
            .OrderBy(p => p.Id, StringComparer.Ordinal)
            .ToList();
    }

    public Profile? Find(string id) =>
        GetAll().FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    private static Profile Load(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize(stream, DevModeJsonContext.Default.Profile)
                ?? throw new InvalidOperationException($"Профиль «{path}» пустой.");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"Не удалось прочитать профиль «{path}»: {ex.Message}", ex);
        }
    }
}

/// <summary>Журнал изменений в файле.</summary>
public sealed class FileJournalStore(string path) : IJournalStore
{
    public JournalSession? Load()
    {
        if (!File.Exists(path))
        {
            return null;
        }

        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize(stream, DevModeJsonContext.Default.JournalSession);
    }

    public void Save(JournalSession session) =>
        AtomicFile.Write(path, s => JsonSerializer.Serialize(s, session, DevModeJsonContext.Default.JournalSession));

    public void Clear()
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}

/// <summary>Статистика сессий. Хранит последние 90 дней.</summary>
public sealed class JsonStatsStore(string path, TimeProvider clock) : IStatsStore
{
    private static readonly TimeSpan Keep = TimeSpan.FromDays(90);
    private readonly Lock _gate = new();

    public void Append(SessionStat stat)
    {
        lock (_gate)
        {
            var cutoff = clock.GetUtcNow() - Keep;
            var loaded = Load();
            if (stat.SessionId != Guid.Empty && loaded.Any(s => s.SessionId == stat.SessionId))
            {
                return;
            }

            var all = loaded.Where(s => s.StartedAt >= cutoff).Append(stat).ToList();
            AtomicFile.Write(path, s => JsonSerializer.Serialize(s, all, DevModeJsonContext.Default.ListSessionStat));
        }
    }

    public IReadOnlyList<SessionStat> Load()
    {
        if (!File.Exists(path))
        {
            return [];
        }

        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize(stream, DevModeJsonContext.Default.ListSessionStat) ?? [];
    }
}

/// <summary>Сериализуемая запись истории использования.</summary>
public sealed class UsageRecord
{
    public DateTimeOffset LastForeground { get; set; }

    public Dictionary<string, int> SwitchesByProfile { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// История использования программ — «память» умного алгоритма.
/// Считается переключение на программу (а не каждые 5 секунд в фокусе), чтобы долгое
/// сидение в одной программе не перевешивало частые короткие обращения к другой.
/// </summary>
public sealed class JsonUsageHistory(string path) : IUsageHistory
{
    private readonly Lock _gate = new();
    private Dictionary<string, UsageRecord>? _cache;
    private string? _lastForeground;

    public AppUsage? Get(string processName)
    {
        lock (_gate)
        {
            return Data().TryGetValue(processName, out var r)
                ? new AppUsage(r.LastForeground, r.SwitchesByProfile)
                : null;
        }
    }

    public void RecordForeground(string processName, string? activeProfileId, DateTimeOffset at)
    {
        lock (_gate)
        {
            var data = Data();
            if (!data.TryGetValue(processName, out var record))
            {
                record = new UsageRecord();
                data[processName] = record;
            }

            record.LastForeground = at;
            if (!string.Equals(_lastForeground, processName, StringComparison.OrdinalIgnoreCase))
            {
                var key = activeProfileId ?? string.Empty;
                record.SwitchesByProfile[key] = record.SwitchesByProfile.GetValueOrDefault(key) + 1;
                _lastForeground = processName;
                AtomicFile.Write(path, s => JsonSerializer.Serialize(s, data, DevModeJsonContext.Default.DictionaryStringUsageRecord));
            }
        }
    }

    private Dictionary<string, UsageRecord> Data()
    {
        if (_cache is not null)
        {
            return _cache;
        }

        if (File.Exists(path))
        {
            using var stream = File.OpenRead(path);
            var loaded = JsonSerializer.Deserialize(stream, DevModeJsonContext.Default.DictionaryStringUsageRecord);
            _cache = loaded is null
                ? new(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, UsageRecord>(loaded, StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            _cache = new(StringComparer.OrdinalIgnoreCase);
        }

        return _cache;
    }
}
