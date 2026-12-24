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
public sealed partial class DevModeJsonContext : JsonSerializerContext;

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
            .OfType<Profile>()
            .OrderBy(p => p.Id, StringComparer.Ordinal)
            .ToList();
    }

    public Profile? Find(string id) =>
        GetAll().FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));

    private static Profile? Load(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize(stream, DevModeJsonContext.Default.Profile);
    }
}

/// <summary>
/// Журнал в файле. Запись атомарная: пишем во временный файл и переименовываем,
/// чтобы сбой посреди записи не оставил битый журнал.
/// </summary>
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

    public void Save(JournalSession session)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
        {
            JsonSerializer.Serialize(stream, session, DevModeJsonContext.Default.JournalSession);
        }

        File.Move(temp, path, overwrite: true);
    }

    public void Clear()
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
