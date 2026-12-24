namespace DevMode.Domain;

/// <summary>
/// Жёсткий список процессов, которые DevMode не трогает никогда, что бы ни было
/// написано в профиле. Профиль может только расширить этот список, но не сократить.
/// </summary>
public static class ProtectedProcesses
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        // Ядро и сессия: завершение или заморозка ведёт к сбою системы.
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "lsaiso", "Memory Compression", "svchost",

        // Оболочка, окна и ввод текста.
        "explorer", "dwm", "sihost", "ctfmon", "fontdrvhost", "TextInputHost",
        "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost",
        "RuntimeBroker", "ApplicationFrameHost", "conhost", "OpenConsole",
        "WindowsTerminal",

        // Безопасность.
        "MsMpEng", "NisSrv", "SecurityHealthService", "SecurityHealthSystray",
        "MpDefenderCoreService", "smartscreen",

        // Звук и драйверы.
        "audiodg", "WUDFHost", "dllhost", "taskhostw", "spoolsv",

        // Сам DevMode.
        "devmode", "DevMode.Cli", "DevMode.Agent", "DevMode.Tray",
    };

    public static bool Contains(string processName) => Names.Contains(processName);

    public static IReadOnlyCollection<string> All => Names;
}
