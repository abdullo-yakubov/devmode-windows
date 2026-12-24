using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using DevMode.Domain;

namespace DevMode.Application;

/// <summary>Команда агенту: status, on, off, profiles, report.</summary>
public sealed record AgentRequest(string Command, string? ProfileId = null);

/// <summary>Ответ агента. Трей опрашивает его раз в несколько секунд.</summary>
public sealed record AgentResponse(
    bool Ok,
    string Message,
    string? ActiveProfile,
    bool ActiveIsAuto,
    double MemoryUsedPercent,
    double AvailableMegabytes,
    double? TemperatureCelsius,
    bool LowMemory,
    bool Hot,
    double FreedTodayMegabytes,
    IReadOnlyList<string> Profiles,
    IReadOnlyList<string> Notifications)
{
    /// <summary>Проект, правила которого добавлены к режиму (например, FAIZA).</summary>
    public string? ActiveProject { get; init; }

    /// <summary>Режим включился от батареи.</summary>
    public bool ActiveIsBattery { get; init; }
}

/// <summary>
/// Очередь уведомлений агента (перерыв, перегрев, нехватка памяти, авто-режим).
/// Трей забирает их при каждом опросе и показывает всплывающими подсказками.
/// </summary>
public sealed class AgentEvents
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _queue = new();

    public void Publish(string message)
    {
        _queue.Enqueue(message);
        while (_queue.Count > 20 && _queue.TryDequeue(out _))
        {
            // старые уведомления, которые никто не забрал, выбрасываем
        }
    }

    public IReadOnlyList<string> Drain()
    {
        var result = new List<string>();
        while (_queue.TryDequeue(out var message))
        {
            result.Add(message);
        }

        return result;
    }
}

/// <summary>Датчик температуры. Null — данных нет (обычное дело на ноутбуках, см. README).</summary>
public interface ITemperatureSensor
{
    double? ReadCelsius();
}

/// <summary>
/// Обработчик команд агента. Без каналов и Windows: тестируется напрямую.
/// </summary>
public sealed class AgentRequestHandler(
    ModeService modes,
    IProfileStore profiles,
    ISystemMetrics metrics,
    ITemperatureSensor temperature,
    IStatsStore stats,
    AutoModeDecider autoMode,
    AgentEvents events,
    TimeProvider clock,
    BatteryModeDecider? battery = null,
    MemoryTrimmer? trimmer = null)
{
    public const double LowMemoryAvailablePercent = 15;
    public const double HotCelsius = 85;

    public AgentResponse Handle(AgentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            switch (request.Command.ToLowerInvariant())
            {
                case "on":
                    var profile = profiles.Find(request.ProfileId ?? string.Empty)
                        ?? throw new InvalidOperationException($"Профиль «{request.ProfileId}» не найден.");
                    var result = modes.Apply(profile);
                    return Status($"Режим «{profile.DisplayName}»: усыплено {result.Suspended}, ограничено {result.Throttled}.");

                case "off":
                    var active = modes.Active;
                    var restored = modes.Rollback();
                    if (modes.Active is { } remaining)
                    {
                        return Status(
                            $"Осталось восстановить изменений: {remaining.Entries.Count}. Повторите выключение режима «{remaining.ProfileId}».",
                            ok: false);
                    }

                    if (active?.IsBattery == true)
                    {
                        battery?.SuppressUntilCharger();
                    }
                    else if (active?.AutoStarted == true)
                    {
                        autoMode.SuppressUntilTriggerRestarts(active.ProfileId);
                    }

                    return Status(active is null
                        ? "Режим не был включён."
                        : $"Восстановлено изменений: {restored}.");

                case "trim" when trimmer is not null:
                    // Белый список берём у включённого режима, иначе у профиля из запроса (обычно dev).
                    var keepFor = (modes.Active is { } running ? profiles.Find(running.ProfileId) : null)
                        ?? profiles.Find(request.ProfileId ?? "dev");
                    var trim = trimmer.TrimNow(keepFor);
                    return Status(trim.Trimmed == 0
                        ? "Сжимать нечего: фоновые программы и так занимают мало."
                        : $"Сжато программ: {trim.Trimmed}, освобождено ~{trim.FreedBytes / 1024 / 1024} МБ.");

                case "status":
                case "profiles":
                    return Status("ok");

                default:
                    return Status($"Неизвестная команда: {request.Command}", ok: false);
            }
        }
        catch (InvalidOperationException ex)
        {
            return Status(ex.Message, ok: false);
        }
    }

    /// <param name="drainEvents">
    /// Забрать уведомления из очереди. Трей забирает их сам, а Telegram-бот только смотрит,
    /// чтобы не «съесть» всплывающие подсказки.
    /// </param>
    public AgentResponse Status(string message, bool ok = true, bool drainEvents = true)
    {
        var memory = metrics.GetMemoryStatus();
        var celsius = temperature.ReadCelsius();
        var active = modes.Active;
        var tz = TimeZoneInfo.Local;
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), tz).DateTime);
        var freedToday = stats.Load()
            .Where(s => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(s.StartedAt, tz).DateTime) == today)
            .Select(s => s.FreedBytes)
            .DefaultIfEmpty(0)
            .Max();
        var current = active is null ? 0 : Math.Max(0, active.AvailableBytesAfter - active.AvailableBytesBefore);

        return new AgentResponse(
            ok,
            message,
            active?.ProfileId,
            active?.IsAutoMode ?? false,
            Math.Round(memory.UsedPercent, 1),
            Math.Round(memory.AvailableBytes / 1024d / 1024d),
            celsius is null ? null : Math.Round(celsius.Value, 1),
            memory.AvailablePercent < LowMemoryAvailablePercent,
            celsius >= HotCelsius,
            Math.Round(Math.Max(freedToday, current) / 1024d / 1024d),
            profiles.GetAll().Select(p => p.Id).ToList(),
            drainEvents ? events.Drain() : [])
        {
            ActiveProject = active?.ProjectName,
            ActiveIsBattery = active?.IsBattery ?? false,
        };
    }
}

/// <summary>
/// Протокол «одна строка JSON туда, одна обратно» поверх именованного канала.
/// Канал доступен только текущему пользователю (так создаёт его NamedPipeServerStream по умолчанию).
/// </summary>
public static class AgentPipe
{
    public const string Name = "DevMode.Agent.v1";

    public static async Task<AgentResponse?> SendAsync(AgentRequest request, TimeSpan timeout, CancellationToken token = default)
    {
        using var client = new NamedPipeClientStream(".", Name, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await client.ConnectAsync(timeout, token).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null; // агент не запущен
        }

        await WriteAsync(client, JsonSerializer.Serialize(request, AgentJsonContext.Default.AgentRequest), token).ConfigureAwait(false);
        var line = await ReadAsync(client, token).ConfigureAwait(false);
        return line is null ? null : JsonSerializer.Deserialize(line, AgentJsonContext.Default.AgentResponse);
    }

    public static async Task ServeOnceAsync(Func<AgentRequest, AgentResponse> handle, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(handle);
        using var server = new NamedPipeServerStream(Name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await server.WaitForConnectionAsync(token).ConfigureAwait(false);

        var line = await ReadAsync(server, token).ConfigureAwait(false);
        if (line is null)
        {
            return;
        }

        AgentResponse response;
        try
        {
            var request = JsonSerializer.Deserialize(line, AgentJsonContext.Default.AgentRequest)
                ?? throw new JsonException("пустой запрос");
            response = handle(request);
        }
        catch (JsonException ex)
        {
            response = new AgentResponse(false, $"Неверный запрос: {ex.Message}", null, false, 0, 0, null, false, false, 0, [], []);
        }

        await WriteAsync(server, JsonSerializer.Serialize(response, AgentJsonContext.Default.AgentResponse), token).ConfigureAwait(false);
    }

    private static async Task WriteAsync(Stream stream, string json, CancellationToken token)
    {
        // Переводы строк внутри значений JSON экранированы, но на всякий случай убираем и сырые.
        var bytes = Encoding.UTF8.GetBytes(json.Replace('\r', ' ').Replace('\n', ' ') + "\n");
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    private static async Task<string?> ReadAsync(Stream stream, CancellationToken token)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        return await reader.ReadLineAsync(token).ConfigureAwait(false);
    }
}
