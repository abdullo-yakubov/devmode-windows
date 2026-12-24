namespace DevMode.Application;

/// <summary>
/// Формат флага StartupApproved, который пишет диспетчер задач при включении и выключении
/// автозагрузки: 12 байт, первый байт — состояние, байты 4–11 — время отключения (FILETIME).
/// Чётный первый байт (0x02, 0x06) — включено, нечётный (0x03, 0x07) — выключено.
/// Запись «как у диспетчера задач» значит, что ты всегда можешь вернуть всё там же вручную.
/// </summary>
public static class StartupApproved
{
    public const int Length = 12;

    public static bool IsEnabled(byte[]? value) =>
        value is null || value.Length == 0 || (value[0] & 0x01) == 0;

    public static byte[] Create(bool enabled, DateTimeOffset at)
    {
        var value = new byte[Length];
        value[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled)
        {
            BitConverter.TryWriteBytes(value.AsSpan(4), at.UtcDateTime.ToFileTimeUtc());
        }

        return value;
    }
}
