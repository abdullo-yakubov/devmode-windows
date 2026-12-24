using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DevMode.Application;

/// <summary>
/// Лимит памяти для WSL 2 и Docker Desktop (он работает внутри WSL). По умолчанию WSL может
/// забрать до половины памяти — на 8 ГБ это 4 ГБ, и процесс vmmem держит её, пока WSL работает.
/// Лимит задаётся в файле %USERPROFILE%\.wslconfig и действует после `wsl --shutdown`.
/// Документация: https://learn.microsoft.com/windows/wsl/wsl-config
/// </summary>
public static partial class WslConfigEditor
{
    /// <summary>Рекомендуемый лимит: около 3/8 памяти, но не меньше 2 ГБ. На 8 ГБ — 3 ГБ.</summary>
    public static string Recommend(long totalBytes)
    {
        var totalGb = totalBytes / (1024d * 1024 * 1024);
        var limit = Math.Max(2, (int)Math.Floor(totalGb * 3 / 8 + 0.25));
        return string.Create(CultureInfo.InvariantCulture, $"{limit}GB");
    }

    /// <summary>Размер в формате WSL: 3GB или 3072MB.</summary>
    public static bool IsValidSize(string? size) => size is not null && Size().IsMatch(size);

    /// <summary>Текущее значение memory в секции [wsl2] или null.</summary>
    public static string? GetMemory(string? text) => FindKey(Lines(text), "wsl2", "memory") is { } i ? ValueOf(Lines(text)[i]) : null;

    /// <summary>
    /// Ставит memory в [wsl2] (и, если нужно, autoMemoryReclaim=gradual в [experimental]:
    /// WSL постепенно отдаёт Windows память, которую освободил). Остальной файл не трогает.
    /// </summary>
    public static string SetMemory(string? text, string size, bool autoReclaim)
    {
        if (!IsValidSize(size))
        {
            throw new ArgumentException($"Размер «{size}» не подходит. Пример: 3GB или 3072MB.", nameof(size));
        }

        var lines = Lines(text);
        Set(lines, "wsl2", "memory", size);
        if (autoReclaim)
        {
            Set(lines, "experimental", "autoMemoryReclaim", "gradual");
        }

        return string.Join("\r\n", lines).TrimEnd() + "\r\n";
    }

    private static void Set(List<string> lines, string section, string key, string value)
    {
        if (FindKey(lines, section, key) is { } existing)
        {
            lines[existing] = $"{key}={value}";
            return;
        }

        var header = lines.FindIndex(l => IsSection(l, section));
        if (header < 0)
        {
            if (lines.Count > 0 && lines[^1].Length > 0)
            {
                lines.Add(string.Empty);
            }

            lines.Add($"[{section}]");
            lines.Add($"{key}={value}");
            return;
        }

        lines.Insert(header + 1, $"{key}={value}");
    }

    private static int? FindKey(List<string> lines, string section, string key)
    {
        string? current = null;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i].Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                current = line[1..^1].Trim();
                continue;
            }

            if (string.Equals(current, section, StringComparison.OrdinalIgnoreCase) &&
                line.Split('=', 2)[0].Trim().Equals(key, StringComparison.OrdinalIgnoreCase) && line.Contains('=', StringComparison.Ordinal))
            {
                return i;
            }
        }

        return null;
    }

    private static bool IsSection(string line, string section) =>
        line.Trim().Equals($"[{section}]", StringComparison.OrdinalIgnoreCase);

    private static string ValueOf(string line) => line.Split('=', 2)[1].Split('#')[0].Trim();

    private static List<string> Lines(string? text) =>
        string.IsNullOrEmpty(text) ? [] : text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => l.TrimEnd()).ToList();

    [GeneratedRegex(@"^[1-9]\d{0,5}(GB|MB)$", RegexOptions.CultureInvariant)]
    private static partial Regex Size();
}

public sealed record WslLimitResult(string? OldMemory, string NewMemory, string NewText, bool Changed);

/// <summary>
/// Применяет лимит к файлу .wslconfig. Перед первым изменением сохраняет копию
/// (или отметку, что файла не было), и `devmode wsl undo` возвращает файл ровно как был.
/// </summary>
public sealed class WslLimiter(string configPath)
{
    private const string AbsentMarker = "# DevMode: файла .wslconfig до изменения не было";

    public string BackupPath => configPath + ".devmode-backup";

    public string? Current => File.Exists(configPath) ? WslConfigEditor.GetMemory(File.ReadAllText(configPath)) : null;

    public WslLimitResult Apply(string size, bool autoReclaim, bool dryRun)
    {
        var original = File.Exists(configPath) ? File.ReadAllText(configPath) : null;
        var updated = WslConfigEditor.SetMemory(original, size, autoReclaim);
        var result = new WslLimitResult(WslConfigEditor.GetMemory(original), size, updated,
            !string.Equals(original, updated, StringComparison.Ordinal));
        if (dryRun || !result.Changed)
        {
            return result;
        }

        if (!File.Exists(BackupPath))
        {
            File.WriteAllText(BackupPath, original ?? AbsentMarker, Encoding.UTF8);
        }

        AtomicFile.Write(configPath, s => s.Write(Encoding.UTF8.GetBytes(updated)));
        return result;
    }

    /// <returns>false — копии нет, возвращать нечего.</returns>
    public bool Undo()
    {
        if (!File.Exists(BackupPath))
        {
            return false;
        }

        var backup = File.ReadAllText(BackupPath);
        if (backup == AbsentMarker)
        {
            File.Delete(configPath);
        }
        else
        {
            AtomicFile.Write(configPath, s => s.Write(Encoding.UTF8.GetBytes(backup)));
        }

        File.Delete(BackupPath);
        return true;
    }
}
