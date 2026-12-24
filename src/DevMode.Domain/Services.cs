namespace DevMode.Domain;

/// <summary>
/// Службы Windows, которые DevMode не останавливает никогда, даже если они указаны в профиле.
/// Остановка любой из них ломает вход в систему, сеть, звук, защиту или обновления.
/// </summary>
public static class ProtectedServices
{
    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        // Ядро служб и безопасность входа.
        "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM", "SamSs", "ProfSvc", "UserManager",
        "CoreMessagingRegistrar", "BrokerInfrastructure", "SystemEventsBroker", "Power",
        "PlugPlay", "Schedule", "gpsvc", "Winmgmt", "EventLog", "CryptSvc", "KeyIso",

        // Сеть.
        "Dhcp", "Dnscache", "nsi", "NlaSvc", "netprofm", "BFE", "mpssvc", "WlanSvc",

        // Защита и обновления.
        "WinDefend", "WdNisSvc", "SecurityHealthService", "wscsvc", "Sense",
        "TrustedInstaller", "wuauserv", "UsoSvc", "BITS",

        // Звук, оболочка, ввод.
        "AudioSrv", "AudioEndpointBuilder", "Themes", "TabletInputService", "TextInputManagementService",
        "ShellHWDetection", "StateRepository", "AppXSvc", "camsvc",
    };

    public static bool Contains(string serviceName) => Names.Contains(serviceName);
}

/// <summary>Состояние службы в момент проверки.</summary>
public enum ServiceRunState
{
    NotFound,
    Stopped,
    Running,
    Other,
}

/// <summary>Запись автозагрузки.</summary>
/// <param name="Name">Имя значения в реестре или файла ярлыка.</param>
/// <param name="Command">Команда запуска.</param>
/// <param name="Location">Где запись хранится.</param>
/// <param name="Enabled">Включена ли (по флагу StartupApproved, как в диспетчере задач).</param>
public sealed record StartupEntry(string Name, string Command, StartupLocation Location, bool Enabled);

public enum StartupLocation
{
    /// <summary>HKCU\...\Run — программы текущего пользователя.</summary>
    CurrentUserRun,

    /// <summary>HKLM\...\Run — программы для всех пользователей (изменение требует прав администратора).</summary>
    LocalMachineRun,

    /// <summary>Папка «Автозагрузка» пользователя.</summary>
    UserStartupFolder,
}
