using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DevMode.Application;

/// <summary>Входящее сообщение боту (только то, что нужно DevMode).</summary>
/// <param name="UpdateId">Номер обновления: следующий запрос просит всё, что после него.</param>
/// <param name="ChatId">Чат, из которого пришло сообщение.</param>
/// <param name="Text">Текст сообщения или null (стикер, фото).</param>
public sealed record TelegramIncoming(int UpdateId, long ChatId, string? Text);

/// <summary>
/// Связь с Telegram. Реальная реализация — на библиотеке Telegram.Bot, в тестах — фейк,
/// поэтому для тестов не нужен ни настоящий бот, ни токен.
/// </summary>
public interface ITelegramGateway
{
    /// <summary>Длинный опрос: ждёт новые сообщения до <paramref name="wait"/>.</summary>
    Task<IReadOnlyList<TelegramIncoming>> GetUpdatesAsync(int offset, TimeSpan wait, CancellationToken token);

    Task SendAsync(long chatId, string text, CancellationToken token);
}

/// <summary>Проверка формата токена BotFather: «123456789:AA…» (число, двоеточие, 30–50 символов).</summary>
public static partial class TelegramTokenFormat
{
    public static bool IsValid(string? token) => token is not null && Pattern().IsMatch(token.Trim());

    [GeneratedRegex(@"^\d{5,15}:[A-Za-z0-9_-]{30,50}$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

/// <summary>Убирает секрет из текста перед записью в журнал: токен не должен попасть в логи.</summary>
public static class SecretRedactor
{
    public static string Redact(string text, string? secret)
    {
        ArgumentNullException.ThrowIfNull(text);
        return string.IsNullOrEmpty(secret) ? text : text.Replace(secret, "***", StringComparison.Ordinal);
    }
}

/// <summary>Когда пора отправить отчёт за день: время наступило, а сегодня отчёт ещё не уходил.</summary>
public static class DailyReportSchedule
{
    public static bool IsDue(DateTime localNow, TimeOnly at, DateOnly? lastSent)
    {
        var today = DateOnly.FromDateTime(localNow);
        return TimeOnly.FromDateTime(localNow) >= at && lastSent != today;
    }
}

/// <summary>
/// Команды бота. Только чтение: бот рассказывает, но ничего не меняет на ноутбуке.
/// Чужим чатам бот отвечает лишь на /start и /id, чтобы ты мог узнать свой chat id.
/// </summary>
public sealed class TelegramCommandHandler(Func<AgentResponse> status, Func<string> dailyReport, Func<string>? weeklyMemory = null)
{
    public const string Help = """
        DevMode на связи. Команды:
        /status — режим, память и температура сейчас
        /report — отчёт за сегодня
        /week — график памяти за неделю
        /id — твой chat id
        Отчёт за день приходит сам, во время из настроек (telegram-time).
        """;

    /// <returns>Текст ответа или null, если отвечать не нужно.</returns>
    public string? Handle(TelegramIncoming message, long? allowedChatId)
    {
        ArgumentNullException.ThrowIfNull(message);
        var text = message.Text?.Trim();
        if (string.IsNullOrEmpty(text) || text[0] != '/')
        {
            return null;
        }

        // «/status@MyDevModeBot» — так команды приходят из групп.
        var command = text.Split(' ', 2)[0].Split('@')[0].ToLowerInvariant();
        if (message.ChatId != allowedChatId)
        {
            return command is "/start" or "/id"
                ? string.Create(CultureInfo.InvariantCulture,
                    $"Привет! Это DevMode. Твой chat id: {message.ChatId}.\nЧтобы бот писал тебе, выполни на ноутбуке:\ndevmode settings telegram-chat {message.ChatId}")
                : null;
        }

        return command switch
        {
            "/start" or "/help" => Help,
            "/status" => FormatStatus(status()),
            "/report" => dailyReport(),
            "/week" => weeklyMemory?.Invoke() ?? "График пока недоступен.",
            "/id" => string.Create(CultureInfo.InvariantCulture, $"Твой chat id: {message.ChatId}"),
            _ => "Не знаю такой команды. Список: /help",
        };
    }

    public static string FormatStatus(AgentResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var ru = CultureInfo.GetCultureInfo("ru-RU");
        var sb = new StringBuilder();
        var mode = response.ActiveProfile is null
            ? "обычный"
            : response.ActiveProfile
              + (response.ActiveProject is { } project ? $" · {project}" : string.Empty)
              + (response.ActiveIsBattery ? " (от батареи)" : response.ActiveIsAuto ? " (авто)" : string.Empty);
        sb.AppendLine(ru, $"Режим: {mode}");
        sb.AppendLine(ru, $"Память: занято {response.MemoryUsedPercent:N0}%, свободно {response.AvailableMegabytes:N0} МБ");
        sb.AppendLine(response.TemperatureCelsius is { } celsius
            ? string.Create(ru, $"Температура: {celsius:N0} °C")
            : "Температура: ноутбук её не отдаёт");
        sb.Append(ru, $"Сегодня освобождалось до {response.FreedTodayMegabytes:N0} МБ");
        return sb.ToString();
    }
}

/// <summary>Дата последнего отправленного отчёта: чтобы после перезапуска агента отчёт не ушёл дважды.</summary>
public interface IReportMarkStore
{
    DateOnly? Load();

    void Save(DateOnly day);
}

/// <summary>Дата в маленьком текстовом файле (telegram-report.txt).</summary>
public sealed class FileReportMarkStore(string path) : IReportMarkStore
{
    public DateOnly? Load() =>
        File.Exists(path) && DateOnly.TryParseExact(File.ReadAllText(path).Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var day)
            ? day
            : null;

    public void Save(DateOnly day) =>
        AtomicFile.Write(path, s => s.Write(Encoding.UTF8.GetBytes(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));
}

/// <summary>
/// Один шаг бота: при необходимости отправить отчёт за день, затем забрать новые сообщения и ответить.
/// Агент вызывает его в цикле. Вся логика здесь, поэтому её проверяют тесты с фейковым Telegram.
/// </summary>
public sealed class TelegramBot(TelegramCommandHandler commands, Func<DateOnly, string> dailyReport, IReportMarkStore marks)
{
    private int _offset;

    /// <summary>С какого номера просить обновления (Telegram отдаёт только новые).</summary>
    public int Offset => _offset;

    /// <returns>Сколько сообщений бот обработал за этот шаг.</returns>
    public async Task<int> PollOnceAsync(
        ITelegramGateway gateway, long? chatId, TimeOnly? reportAt, DateTime localNow, TimeSpan wait, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(gateway);

        if (chatId is { } chat && reportAt is { } at && DailyReportSchedule.IsDue(localNow, at, marks.Load()))
        {
            var today = DateOnly.FromDateTime(localNow);
            await gateway.SendAsync(chat, dailyReport(today), token).ConfigureAwait(false);
            marks.Save(today); // отмечаем только после успешной отправки
        }

        var updates = await gateway.GetUpdatesAsync(_offset, wait, token).ConfigureAwait(false);
        foreach (var update in updates)
        {
            _offset = Math.Max(_offset, update.UpdateId + 1);
            if (commands.Handle(update, chatId) is { } reply)
            {
                await gateway.SendAsync(update.ChatId, reply, token).ConfigureAwait(false);
            }
        }

        return updates.Count;
    }
}
