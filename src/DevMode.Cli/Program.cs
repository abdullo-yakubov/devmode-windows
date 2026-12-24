using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using DevMode.Domain;
using DevMode.Infrastructure.Windows;

[assembly: SupportedOSPlatform("windows")]

Console.OutputEncoding = Encoding.UTF8;

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("DevMode работает только в Windows.");
    return 2;
}

var host = new DevModeHost();
var command = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
var dryRun = args.Contains("--dry-run", StringComparer.OrdinalIgnoreCase);

try
{
    return command switch
    {
        "status" => Status(host),
        "top" => Top(host, ParseInt(args, "--count", 15)),
        "on" when args.Length > 1 => On(host, args[1], dryRun),
        "off" => Off(host),
        "explain" when args.Length > 1 => Explain(host, args[1], args.Length > 2 ? args[2] : "dev"),
        "profiles" => ListProfiles(host),
        _ => Help(),
    };
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static int Status(DevModeHost host)
{
    var memory = host.Metrics.GetMemoryStatus();
    var processes = host.Processes.GetProcesses();
    var session = host.Journal.Load();

    Console.WriteLine($"Память: {Mb(memory.TotalBytes - memory.AvailableBytes)} из {Mb(memory.TotalBytes)} ({memory.UsedPercent:F0}%)");
    Console.WriteLine($"Свободно: {Mb(memory.AvailableBytes)}");
    Console.WriteLine($"Процессов: {processes.Count}");
    Console.WriteLine(session is null
        ? "Режим: обычный"
        : $"Режим: {session.ProfileId}, изменений в журнале: {session.Entries.Count}");
    return 0;
}

static int Top(DevModeHost host, int count)
{
    // Группируем по имени: 30 процессов браузера — это одна программа.
    var groups = host.Processes.GetProcesses()
        .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
        .Select(g => (Name: g.Key, Count: g.Count(), Bytes: g.Sum(p => p.PrivateBytes)))
        .OrderByDescending(g => g.Bytes)
        .Take(count);

    Console.WriteLine($"{"Программа",-32} {"Процессов",10} {"Память",12}");
    foreach (var (name, processCount, bytes) in groups)
    {
        Console.WriteLine($"{name,-32} {processCount,10} {Mb(bytes),12}");
    }

    return 0;
}

static int On(DevModeHost host, string profileId, bool dryRun)
{
    var profile = host.Profiles.Find(profileId)
        ?? throw new InvalidOperationException($"Профиль «{profileId}» не найден в {host.ProfilesDirectory}");

    var plan = host.Modes.Preview(profile);
    var toSuspend = plan.Where(a => a.Kind == ProcessActionKind.Suspend).ToList();
    var toThrottle = plan.Where(a => a.Kind == ProcessActionKind.Throttle).ToList();
    var expected = toSuspend.Sum(a => a.Process.PrivateBytes);

    Console.WriteLine($"Профиль: {profile.DisplayName}");
    Console.WriteLine($"Усыпить: {toSuspend.Count} процессов (до ~{Mb(expected)} памяти)");
    foreach (var action in toSuspend.OrderByDescending(a => a.Process.PrivateBytes).Take(10))
    {
        Console.WriteLine($"  - {action.Process.Name} ({action.Process.Pid}), {Mb(action.Process.PrivateBytes)}");
    }

    Console.WriteLine($"Ограничить (режим эффективности): {toThrottle.Count} процессов");
    if (profile.Power?.MaxProcessorStatePercent is { } max)
    {
        Console.WriteLine($"Питание: максимальное состояние процессора {max}%");
    }

    if (dryRun)
    {
        Console.WriteLine();
        Console.WriteLine("Пробный прогон: ничего не изменено.");
        return 0;
    }

    var before = host.Metrics.GetMemoryStatus();
    var result = host.Modes.Apply(profile);
    Thread.Sleep(TimeSpan.FromSeconds(2)); // дать системе пересчитать память
    var after = host.Metrics.GetMemoryStatus();

    Console.WriteLine();
    Console.WriteLine($"Готово. Усыплено: {result.Suspended}, ограничено: {result.Throttled}, пропущено: {result.Failed}.");
    Console.WriteLine($"Свободная память: {Mb(before.AvailableBytes)} → {Mb(after.AvailableBytes)}");
    Console.WriteLine("Вернуть всё как было: devmode off");
    return 0;
}

static int Off(DevModeHost host)
{
    var restored = host.Modes.Rollback();
    Console.WriteLine(restored == 0 ? "Режим не был включён." : $"Восстановлено изменений: {restored}.");
    return 0;
}

static int Explain(DevModeHost host, string processName, string profileId)
{
    var profile = host.Profiles.Find(profileId)
        ?? throw new InvalidOperationException($"Профиль «{profileId}» не найден.");
    var matches = host.Modes.Preview(profile)
        .Where(a => string.Equals(a.Process.Name, processName, StringComparison.OrdinalIgnoreCase))
        .ToList();

    if (matches.Count == 0)
    {
        Console.WriteLine($"Процесс «{processName}» сейчас не запущен.");
        return 0;
    }

    foreach (var action in matches)
    {
        Console.WriteLine($"{action.Process.Name} ({action.Process.Pid}): {Describe(action)}");
    }

    return 0;
}

static int ListProfiles(DevModeHost host)
{
    foreach (var profile in host.Profiles.GetAll())
    {
        Console.WriteLine($"{profile.Id,-10} {profile.DisplayName} — {profile.Description}");
    }

    return 0;
}

static int Help()
{
    Console.WriteLine("""
        DevMode — режим разработчика для Windows

          devmode status                 память, процессы, текущий режим
          devmode top [--count 15]       кто ест память (по программам)
          devmode profiles               список профилей
          devmode on <профиль> [--dry-run]  включить режим (с --dry-run только показать план)
          devmode off                    вернуть всё как было
          devmode explain <процесс> [профиль]  почему процесс тронут или не тронут
        """);
    return 0;
}

static string Describe(PlannedProcessAction action) => (action.Kind, action.Reason) switch
{
    (_, DecisionReason.ProtectedBySystemList) => "системный процесс, не трогаем никогда",
    (_, DecisionReason.SystemSession) => "работает в системной сессии (служба), не трогаем",
    (_, DecisionReason.InProfileAllowList) => "в белом списке профиля",
    (_, DecisionReason.ChildOfAllowedProcess) => "дочерний процесс программы из белого списка",
    (_, DecisionReason.ForegroundWindow) => "окно сейчас в фокусе",
    (ProcessActionKind.Suspend, _) => "будет усыплён, память освободится",
    (ProcessActionKind.Throttle, DecisionReason.BelowMemoryThreshold) => "маленький, только ограничим",
    (ProcessActionKind.Throttle, _) => "будет работать в режиме эффективности",
    _ => "оставляем как есть",
};

static string Mb(long bytes) => (bytes / 1024d / 1024d).ToString("N0", CultureInfo.CurrentCulture) + " МБ";

static int ParseInt(string[] args, string name, int fallback)
{
    var index = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
    return index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], out var value) ? value : fallback;
}
