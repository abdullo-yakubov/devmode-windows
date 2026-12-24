using System.Text.Json;
using System.Text.Json.Serialization;

namespace DevMode.Application;

/// <summary>
/// Настройки DevMode (файл settings.json в %LOCALAPPDATA%\DevMode).
/// Каждое напоминание включается и выключается отдельно — в трее или командой `devmode settings`.
/// </summary>
public sealed class DevModeSettings
{
    /// <summary>Предупреждать, когда свободно меньше 15% памяти.</summary>
    public bool NotifyLowMemory { get; set; } = true;

    /// <summary>Предупреждать о перегреве (если ноутбук отдаёт температуру).</summary>
    public bool NotifyOverheat { get; set; } = true;

    /// <summary>Напоминать о перерыве.</summary>
    public bool NotifyBreak { get; set; } = true;

    /// <summary>Сообщать, когда авто-режим сам включил или выключил профиль.</summary>
    public bool NotifyAutoMode { get; set; } = true;

    /// <summary>Через сколько минут непрерывной работы напоминать о перерыве.</summary>
    public int BreakAfterMinutes { get; set; } = 120;

    /// <summary>Авто-режим: включать профиль сам, когда открыт VS Code; по умолчанию выключен.</summary>
    public bool AutoModeEnabled { get; set; }

    /// <summary>Горячая клавиша: включить/выключить профиль по умолчанию.</summary>
    public string Hotkey { get; set; } = "Ctrl+Alt+D";

    /// <summary>Профиль для горячей клавиши.</summary>
    public string HotkeyProfile { get; set; } = "dev";

    /// <summary>Профили под проект: узнавать проект по окну редактора и добавлять его правила. По умолчанию выключено.</summary>
    public bool ProjectProfilesEnabled { get; set; }

    /// <summary>Режим от батареи: отключил зарядку — фон урезается сам. По умолчанию выключен.</summary>
    public bool BatteryModeEnabled { get; set; }

    /// <summary>Сообщать, когда режим от батареи включился или выключился.</summary>
    public bool NotifyBattery { get; set; } = true;

    /// <summary>Профиль для режима от батареи.</summary>
    public string BatteryProfile { get; set; } = "battery";

    /// <summary>Telegram-бот: отчёт за день и команды /status, /report. По умолчанию выключен.</summary>
    public bool TelegramEnabled { get; set; }

    /// <summary>
    /// Токен бота от BotFather. Хранится только в этом локальном файле (или в переменной
    /// окружения DEVMODE_TELEGRAM_TOKEN) и нигде не выводится. В репозиторий не попадает.
    /// </summary>
    public string? TelegramToken { get; set; }

    /// <summary>Твой chat id: бот отвечает и пишет только в этот чат.</summary>
    public long? TelegramChatId { get; set; }

    /// <summary>Во сколько присылать отчёт за день (местное время, ЧЧ:ММ).</summary>
    public string TelegramReportTime { get; set; } = "21:00";

    /// <summary>Переменная окружения с токеном: удобно, чтобы токен не лежал даже в файле настроек.</summary>
    public const string TelegramTokenVariable = "DEVMODE_TELEGRAM_TOKEN";

    /// <summary>Токен из переменной окружения, а если её нет — из настроек.</summary>
    public string? ResolveTelegramToken()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable(TelegramTokenVariable);
        return string.IsNullOrWhiteSpace(fromEnvironment) ? TelegramToken : fromEnvironment.Trim();
    }

    /// <summary>Время отчёта или null, если записано неверно.</summary>
    public TimeOnly? ParseReportTime() =>
        TimeOnly.TryParseExact(TelegramReportTime, "H:mm", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var time) ? time : null;

    /// <summary>Меняет одну настройку по имени. Возвращает false, если имя или значение неверные.</summary>
    public bool TrySet(string name, string value)
    {
        ArgumentNullException.ThrowIfNull(name);
        switch (name.ToLowerInvariant())
        {
            case "lowmemory": return TryBool(value, v => NotifyLowMemory = v);
            case "overheat": return TryBool(value, v => NotifyOverheat = v);
            case "break": return TryBool(value, v => NotifyBreak = v);
            case "automode-notify": return TryBool(value, v => NotifyAutoMode = v);
            case "automode": return TryBool(value, v => AutoModeEnabled = v);
            case "break-minutes" when int.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var minutes) && minutes is >= 15 and <= 600:
                BreakAfterMinutes = minutes;
                return true;
            case "hotkey" when HotkeyParser.TryParse(value, out _):
                Hotkey = value;
                return true;
            case "hotkey-profile" when value.Length > 0:
                HotkeyProfile = value;
                return true;
            case "projects": return TryBool(value, v => ProjectProfilesEnabled = v);
            case "battery": return TryBool(value, v => BatteryModeEnabled = v);
            case "battery-notify": return TryBool(value, v => NotifyBattery = v);
            case "battery-profile" when value.Length > 0:
                BatteryProfile = value;
                return true;
            case "telegram": return TryBool(value, v => TelegramEnabled = v);
            case "telegram-token" when TelegramTokenFormat.IsValid(value):
                TelegramToken = value.Trim();
                return true;
            case "telegram-token" when value is "-" or "none" or "нет":
                TelegramToken = null;
                return true;
            case "telegram-chat" when long.TryParse(value, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var chat) && chat != 0:
                TelegramChatId = chat;
                return true;
            case "telegram-time" when TimeOnly.TryParseExact(value, "H:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _):
                TelegramReportTime = value;
                return true;
            default:
                return false;
        }
    }

    private static bool TryBool(string value, Action<bool> set)
    {
        bool? parsed = value.ToLowerInvariant() switch
        {
            "on" or "true" or "1" or "вкл" or "да" => true,
            "off" or "false" or "0" or "выкл" or "нет" => false,
            _ => null,
        };
        if (parsed is { } v)
        {
            set(v);
            return true;
        }

        return false;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(DevModeSettings))]
public sealed partial class SettingsJsonContext : JsonSerializerContext;

public sealed class SettingsStore(string path)
{
    public string? LastLoadError { get; private set; }

    public DevModeSettings Load()
    {
        if (!File.Exists(path))
        {
            LastLoadError = null;
            return new DevModeSettings();
        }

        try
        {
            using var stream = File.OpenRead(path);
            var settings = JsonSerializer.Deserialize(stream, SettingsJsonContext.Default.DevModeSettings);
            if (settings is null)
            {
                LastLoadError = $"Файл настроек «{path}» пустой или содержит null. Авто-режим выключен.";
                return new DevModeSettings();
            }

            LastLoadError = null;
            return settings;
        }
        catch (JsonException ex)
        {
            LastLoadError = $"Не удалось прочитать настройки «{path}»: {ex.Message}. Авто-режим выключен.";
            return new DevModeSettings();
        }
    }

    public void Save(DevModeSettings settings)
    {
        if (LastLoadError is not null)
        {
            throw new InvalidOperationException($"{LastLoadError} Исправьте файл перед сохранением, чтобы не потерять настройки.");
        }

        AtomicFile.Write(path, s => JsonSerializer.Serialize(s, settings, SettingsJsonContext.Default.DevModeSettings));
        LastLoadError = null;
    }
}

/// <summary>Горячая клавиша в виде «Ctrl+Alt+D».</summary>
/// <param name="Modifiers">Флаги MOD_ALT=1, MOD_CONTROL=2, MOD_SHIFT=4, MOD_WIN=8 (как в RegisterHotKey).</param>
/// <param name="Key">Код клавиши: буква A–Z, цифра 0–9 или F1–F12 (виртуальный код Windows).</param>
public sealed record Hotkey(uint Modifiers, uint Key);

public static class HotkeyParser
{
    public static bool TryParse(string? text, out Hotkey hotkey)
    {
        hotkey = new Hotkey(0, 0);
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        uint modifiers = 0;
        uint key = 0;
        foreach (var part in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToUpperInvariant())
            {
                case "CTRL" or "CONTROL": modifiers |= 2; break;
                case "ALT": modifiers |= 1; break;
                case "SHIFT": modifiers |= 4; break;
                case "WIN": modifiers |= 8; break;
                case { Length: 1 } single when char.IsAsciiLetterOrDigit(single[0]):
                    key = char.ToUpperInvariant(single[0]);
                    break;
                case { Length: 2 or 3 } f when f[0] == 'F' && int.TryParse(f.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 12:
                    key = (uint)(0x70 + n - 1);
                    break;
                default:
                    return false;
            }
        }

        // Без модификатора горячая клавиша перехватит обычный ввод — не разрешаем.
        if (modifiers == 0 || key == 0)
        {
            return false;
        }

        hotkey = new Hotkey(modifiers, key);
        return true;
    }
}

/// <summary>
/// Напоминание о перерыве. Считает непрерывную работу: если ты отошёл от ноутбука
/// больше чем на 5 минут (нет ввода), отсчёт начинается заново.
/// </summary>
public sealed class BreakReminder(TimeProvider clock)
{
    public static readonly TimeSpan AwayResets = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RepeatAfter = TimeSpan.FromMinutes(20);

    private DateTimeOffset? _workStarted;
    private DateTimeOffset? _lastReminded;

    /// <param name="idleFor">Сколько времени не было ввода с клавиатуры и мыши.</param>
    /// <param name="workLimit">Через сколько непрерывной работы напомнить.</param>
    /// <returns>true — пора напомнить о перерыве.</returns>
    public bool Tick(TimeSpan idleFor, TimeSpan workLimit)
    {
        var now = clock.GetUtcNow();
        if (idleFor >= AwayResets)
        {
            _workStarted = null; // перерыв уже был
            _lastReminded = null;
            return false;
        }

        _workStarted ??= now - idleFor;
        if (now - _workStarted < workLimit)
        {
            return false;
        }

        if (_lastReminded is { } last && now - last < RepeatAfter)
        {
            return false; // не надоедаем: повтор не чаще раза в 20 минут
        }

        _lastReminded = now;
        return true;
    }
}
