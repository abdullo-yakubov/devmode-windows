using DevMode.Application;
using Telegram.Bot;
using Telegram.Bot.Types.Enums;

namespace DevMode.Infrastructure.Telegram;

/// <summary>
/// Связь с Telegram через библиотеку Telegram.Bot. Бот работает длинным опросом (getUpdates):
/// ноутбуку не нужен белый IP и открытые порты, он сам спрашивает Telegram о новых сообщениях.
/// </summary>
public sealed class TelegramBotGateway(string token, HttpClient? http = null) : ITelegramGateway
{
    private static readonly UpdateType[] OnlyMessages = [UpdateType.Message];
    private readonly TelegramBotClient _client = new(token, http);

    public async Task<IReadOnlyList<TelegramIncoming>> GetUpdatesAsync(int offset, TimeSpan wait, CancellationToken token)
    {
        var updates = await _client.GetUpdates(offset, limit: 20, timeout: (int)wait.TotalSeconds, allowedUpdates: OnlyMessages,
            cancellationToken: token).ConfigureAwait(false);
        return updates
            .Where(u => u.Message is not null)
            .Select(u => new TelegramIncoming(u.Id, u.Message!.Chat.Id, u.Message.Text))
            .ToList();
    }

    public Task SendAsync(long chatId, string text, CancellationToken token) =>
        _client.SendMessage(chatId, text, cancellationToken: token);
}
