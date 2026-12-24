using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using DevMode.Application;
using DevMode.Domain;
using DevMode.Infrastructure.Windows;

[assembly: SupportedOSPlatform("windows")]

Console.OutputEncoding = Encoding.UTF8;

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("DevMode работает только в Windows.");
    return 2;
}

using var host = new DevModeHost();
var command = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
var dryRun = Has(args, "--dry-run");

try
{
    return command switch
    {
        "status" => Commands.Status(host),
        "top" => Commands.Top(host, IntOption(args, "--count", 15)),
        "profiles" => Commands.ListProfiles(host),
        "on" when args.Length > 1 => Commands.On(host, args[1], dryRun),
        "off" => Commands.Off(host),
        "explain" when args.Length > 1 => Commands.Explain(host, args[1], args.Length > 2 ? args[2] : "dev"),
        "measure" when args.Length > 1 => Commands.Measure(host, args[1], IntOption(args, "--seconds", 30)),
        "report" => Commands.Report(host, IntOption(args, "--days-ago", 0)),
        "startup" => Commands.Startup(host, args.Skip(1).Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray(), dryRun),
        "run" => Commands.Run(host, args),
        "settings" => Commands.Settings(host, args.Skip(1).ToArray()),
        "project" => Commands.Project(host, args.Length > 1 ? args[1] : "dev"),
        "wsl" => Commands.Wsl(host, args.Skip(1).Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray(), dryRun),
        "week" => Commands.Week(host),
        "telegram" when args.Length > 1 && args[1].Equals("test", StringComparison.OrdinalIgnoreCase) => Commands.TelegramTest(host),
        _ => Commands.Help(),
    };
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static bool Has(string[] args, string flag) => args.Contains(flag, StringComparer.OrdinalIgnoreCase);

static int IntOption(string[] args, string name, int fallback)
{
    var index = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
    return index >= 0 && index + 1 < args.Length && int.TryParse(args[index + 1], CultureInfo.InvariantCulture, out var value)
        ? value
        : fallback;
}

/// <summary>Команды консольной утилиты. Каждая — отдельный метод, чтобы было легко читать.</summary>
internal static class Commands
{
    public static int Status(DevModeHost host)
    {
        var memory = host.Metrics.GetMemoryStatus();
        var processes = host.Processes.GetProcesses();
        var session = host.Journal.Load();
        var celsius = host.Temperature.ReadCelsius();

        Console.WriteLine($"Память: {Mb(memory.TotalBytes - memory.AvailableBytes)} из {Mb(memory.TotalBytes)} ({memory.UsedPercent:F0}%)");
        Console.WriteLine($"Свободно: {Mb(memory.AvailableBytes)}");
        Console.WriteLine($"Процессов: {processes.Count}");
        Console.WriteLine(celsius is null ? "Температура: нет данных от ноутбука" : $"Температура (зона ACPI): {celsius:F0} °C");
        Console.WriteLine(session is null
            ? "Режим: обычный"
            : $"Режим: {session.ProfileId}{(session.ProjectName is { } project ? $" · {project}" : string.Empty)}{Who(session)}, с {session.StartedAt.ToLocalTime():HH:mm}, изменений: {session.Entries.Count}");
        var power = host.Power.GetStatus();
        if (power.Line != PowerLine.Unknown)
        {
            var charge = power.BatteryPercent is { } percent ? $", заряд {percent}%" : string.Empty;
            Console.WriteLine($"Питание: {(power.Line == PowerLine.Battery ? "от батареи" : "от сети")}{charge}");
        }

        return 0;

        static string Who(JournalSession s) => s.IsBattery ? " (от батареи)" : s.AutoStarted ? " (авто)" : string.Empty;
    }

    public static int Top(DevModeHost host, int count)
    {
        // Группируем по имени: 30 процессов браузера — это одна программа.
        var groups = host.Processes.GetProcesses(measureCpu: true)
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.Key, Count: g.Count(), Bytes: g.Sum(p => p.PrivateBytes), Cpu: g.Sum(p => p.CpuPercent)))
            .OrderByDescending(g => g.Bytes)
            .Take(count);

        Console.WriteLine($"{"Программа",-32} {"Процессов",10} {"Память",12} {"CPU",7}");
        foreach (var (name, processCount, bytes, cpu) in groups)
        {
            Console.WriteLine($"{name,-32} {processCount,10} {Mb(bytes),12} {cpu,6:F1}%");
        }

        return 0;
    }

    public static int ListProfiles(DevModeHost host)
    {
        foreach (var profile in host.Profiles.GetAll())
        {
            var auto = profile.AutoStartOn.Count > 0 ? $" [авто: {string.Join(", ", profile.AutoStartOn)}]" : string.Empty;
            Console.WriteLine($"{profile.Id,-8} {profile.DisplayName} — {profile.Description}{auto}");
        }

        return 0;
    }

    public static int On(DevModeHost host, string profileId, bool dryRun)
    {
        var profile = host.Modes.Resolve(FindProfile(host, profileId));
        var plan = host.Modes.Preview(profile);
        var toSuspend = plan.Where(a => a.Kind == ProcessActionKind.Suspend).ToList();
        var toThrottle = plan.Where(a => a.Kind == ProcessActionKind.Throttle).ToList();

        Console.WriteLine($"Профиль: {profile.DisplayName}{(profile.Smart ? " (умный алгоритм)" : string.Empty)}");
        Console.WriteLine($"Усыпить: {toSuspend.Count} процессов (до ~{Mb(toSuspend.Sum(a => a.Process.PrivateBytes))} памяти)");
        foreach (var action in toSuspend.OrderByDescending(a => a.Process.PrivateBytes).Take(10))
        {
            var score = action.Score is { } s ? $", оценка {s.Total:F2}" : string.Empty;
            Console.WriteLine($"  - {action.Process.Name} ({action.Process.Pid}), {Mb(action.Process.PrivateBytes)}{score}");
        }

        Console.WriteLine($"Ограничить (режим эффективности): {toThrottle.Count} процессов");
        if (profile.StopServices.Count > 0)
        {
            Console.WriteLine($"Остановить службы: {string.Join(", ", profile.StopServices)}");
        }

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

        var result = host.Modes.Apply(FindProfile(host, profileId));
        Console.WriteLine();
        Console.WriteLine($"Готово. Усыплено: {result.Suspended}, ограничено: {result.Throttled}, служб остановлено: {result.ServicesStopped}, пропущено: {result.Failed}.");
        Console.WriteLine($"Свободная память: {Mb(result.AvailableBytesBefore)} → {Mb(result.AvailableBytesAfter)}");
        foreach (var error in result.Errors.Take(5))
        {
            Console.WriteLine($"  ! {error}");
        }

        Console.WriteLine("Вернуть всё как было: devmode off");
        return 0;
    }

    public static int Off(DevModeHost host)
    {
        // Если агент запущен, выключаем через него: тогда авто-режим и режим от батареи
        // знают, что ты выключил их сам, и не включатся снова через полминуты.
        var viaAgent = AgentPipe.SendAsync(new AgentRequest("off"), TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        if (viaAgent is not null)
        {
            (viaAgent.Ok ? Console.Out : Console.Error).WriteLine(viaAgent.Message);
            return viaAgent.Ok ? 0 : 1;
        }

        var wasActive = host.Modes.Active is not null;
        var restored = host.Modes.Rollback();
        if (host.Modes.Active is { } remaining)
        {
            Console.Error.WriteLine($"Не удалось восстановить все изменения. Осталось: {remaining.Entries.Count}. Повторите `devmode off`.");
            return 1;
        }

        Console.WriteLine(wasActive ? $"Восстановлено изменений: {restored}." : "Режим не был включён.");
        return 0;
    }

    public static int Explain(DevModeHost host, string processName, string profileId)
    {
        var profile = FindProfile(host, profileId);
        var matches = host.Modes.Preview(profile)
            .Where(a => string.Equals(a.Process.Name, ActionPlannerName(processName), StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count == 0)
        {
            Console.WriteLine($"Процесс «{processName}» сейчас не запущен.");
            return 0;
        }

        foreach (var action in matches)
        {
            Console.WriteLine($"{action.Process.Name} ({action.Process.Pid}), {Mb(action.Process.PrivateBytes)}: {Describe(action)}");
            if (action.Score is { } s)
            {
                Console.WriteLine($"    память {s.Memory:F2} × {ProcessScorer.MemoryWeight} + процессор {s.Cpu:F2} × {ProcessScorer.CpuWeight}" +
                                  $" + давность {s.Idle:F2} × {ProcessScorer.IdleWeight}, привычка {s.Habit:F2} → оценка {s.Total:F2}" +
                                  $" (усыпить от {profile.SuspendScore}, ограничить от {profile.ThrottleScore})");
            }
        }

        return 0;
    }

    public static int Measure(DevModeHost host, string profileId, int seconds)
    {
        var profile = FindProfile(host, profileId);
        if (host.Modes.Active is not null)
        {
            throw new InvalidOperationException("Сначала выключите текущий режим: devmode off");
        }

        seconds = Math.Clamp(seconds, 10, 300);
        Console.WriteLine($"Замер «до»: {seconds} с. Работай как обычно, не закрывай программы.");
        var before = Sample(host, seconds);

        Console.WriteLine($"Включаю «{profile.DisplayName}»…");
        host.Modes.Apply(profile);
        Thread.Sleep(TimeSpan.FromSeconds(10)); // дать системе успокоиться

        Console.WriteLine($"Замер «после»: {seconds} с.");
        var after = Sample(host, seconds);

        var report = ReportBuilder.Measurement(profile.DisplayName, before, after, DateTimeOffset.Now);
        Directory.CreateDirectory(host.ReportsDirectory);
        var path = Path.Combine(host.ReportsDirectory, $"measure-{DateTime.Now:yyyyMMdd-HHmm}.md");
        File.WriteAllText(path, report);

        Console.WriteLine();
        Console.WriteLine(report);
        Console.WriteLine($"Отчёт сохранён: {path}");
        Console.WriteLine("Режим остаётся включённым. Выключить: devmode off");
        return 0;
    }

    public static int Report(DevModeHost host, int daysAgo)
    {
        var day = DateOnly.FromDateTime(DateTime.Now).AddDays(-Math.Abs(daysAgo));
        Console.WriteLine(ReportBuilder.Daily(host.Stats.Load(), day, TimeZoneInfo.Local));
        return 0;
    }

    public static int Startup(DevModeHost host, string[] args, bool dryRun)
    {
        var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "list";
        var cleaner = new StartupCleaner(host.Startup, host.StartupLog, DevModeHost.IsElevated);
        switch (sub)
        {
            case "suggest":
                var advice = StartupAdvisor.Advise(host.Startup.List()).Where(a => a.Entry.Enabled).ToList();
                foreach (var group in advice.GroupBy(a => a.Verdict))
                {
                    Console.WriteLine(group.Key switch
                    {
                        StartupVerdict.Suggest => "Можно не запускать с Windows:",
                        StartupVerdict.Unknown => "Неизвестные (решай сам):",
                        _ => "Нужны системе, не трогаем:",
                    });
                    foreach (var a in group)
                    {
                        Console.WriteLine($"  {a.Entry.Name,-34} {a.Reason}");
                    }
                }

                Console.WriteLine();
                Console.WriteLine("Ничего не изменено. Выключить предложенное: devmode startup clean (сначала можно с --dry-run)");
                return 0;

            case "clean":
                var result = cleaner.Clean(dryRun);
                Console.WriteLine(result.Disabled.Count == 0
                    ? "Лишнего в автозагрузке не найдено."
                    : $"{(dryRun ? "Будут выключены" : "Выключены")}: {string.Join(", ", result.Disabled.Select(a => a.Entry.Name))}");
                foreach (var skipped in result.Skipped)
                {
                    Console.WriteLine($"  пропущено: {skipped}");
                }

                Console.WriteLine(dryRun
                    ? "Пробный прогон: ничего не изменено."
                    : "Изменения вступят в силу при следующем входе в Windows. Вернуть всё: devmode startup undo");
                return 0;

            case "undo":
                Console.WriteLine($"Снова включено программ: {cleaner.Undo()}.");
                return 0;
        }

        var entries = host.Startup.List();
        if (sub == "list")
        {
            Console.WriteLine($"{"Программа",-36} {"Где",-14} Состояние");
            foreach (var e in entries)
            {
                Console.WriteLine($"{e.Name,-36} {Where(e.Location),-14} {(e.Enabled ? "включена" : "отключена")}");
            }

            Console.WriteLine();
            Console.WriteLine("Отключить: devmode startup disable <имя>   Включить: devmode startup enable <имя>");
            Console.WriteLine("Что можно убрать: devmode startup suggest");
            return 0;
        }

        if (sub is "disable" or "enable" && args.Length > 1)
        {
            var entry = entries.FirstOrDefault(e => string.Equals(e.Name, args[1], StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"В автозагрузке нет «{args[1]}». Список: devmode startup list");
            host.Startup.SetEnabled(entry, sub == "enable");
            Console.WriteLine($"{entry.Name}: {(sub == "enable" ? "включена" : "отключена")} (так же, как в диспетчере задач).");
            return 0;
        }

        return Help();
    }

    /// <summary>devmode run [--cpu 60] [--mem 1536] -- команда аргументы…</summary>
    public static int Run(DevModeHost host, string[] args)
    {
        var separator = Array.IndexOf(args, "--");
        if (separator < 0 || separator == args.Length - 1)
        {
            throw new InvalidOperationException("Пример: devmode run --cpu 60 --mem 1536 -- dotnet build");
        }

        var options = args[..separator];
        int? cpu = Value(options, "--cpu");
        int? mem = Value(options, "--mem");
        var limits = new JobLimits(cpu ?? 70, mem);
        Console.WriteLine($"Запуск с лимитами: CPU {limits.CpuPercent}%{(mem is null ? string.Empty : $", память {mem} МБ")}");
        return host.Jobs.Run(limits, args[separator + 1], args[(separator + 2)..]);

        static int? Value(string[] o, string name)
        {
            var i = Array.FindIndex(o, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < o.Length && int.TryParse(o[i + 1], CultureInfo.InvariantCulture, out var v) ? v : null;
        }
    }

    public static int Settings(DevModeHost host, string[] args)
    {
        var settings = host.Settings.Load();
        if (host.Settings.LastLoadError is { } loadError)
        {
            Console.Error.WriteLine($"Предупреждение: {loadError}");
        }

        if (args.Length >= 2)
        {
            if (!settings.TrySet(args[0], args[1]))
            {
                throw new InvalidOperationException($"Не понял настройку «{args[0]} {args[1]}». Посмотреть список: devmode settings");
            }

            host.Settings.Save(settings);
            Console.WriteLine("Сохранено. Агент применит настройку в течение 5 секунд.");
        }

        Console.WriteLine($"lowmemory        {OnOff(settings.NotifyLowMemory)}   напоминание о нехватке памяти");
        Console.WriteLine($"overheat         {OnOff(settings.NotifyOverheat)}   напоминание о перегреве");
        Console.WriteLine($"break            {OnOff(settings.NotifyBreak)}   напоминание о перерыве");
        Console.WriteLine($"break-minutes    {settings.BreakAfterMinutes,-4}  через сколько минут напоминать");
        Console.WriteLine($"automode         {OnOff(settings.AutoModeEnabled)}   авто-режим (открыл VS Code — режим включился)");
        Console.WriteLine($"automode-notify  {OnOff(settings.NotifyAutoMode)}   сообщать о включении авто-режима");
        Console.WriteLine($"hotkey           {settings.Hotkey}   горячая клавиша (работает, когда открыт трей)");
        Console.WriteLine($"hotkey-profile   {settings.HotkeyProfile}");
        Console.WriteLine($"projects         {OnOff(settings.ProjectProfilesEnabled)}   профили под проект (FAIZA → база и Docker не трогаем)");
        Console.WriteLine($"battery          {OnOff(settings.BatteryModeEnabled)}   режим от батареи (отключил зарядку — фон урезан)");
        Console.WriteLine($"battery-notify   {OnOff(settings.NotifyBattery)}   сообщать о режиме от батареи");
        Console.WriteLine($"battery-profile  {settings.BatteryProfile}");
        Console.WriteLine($"telegram         {OnOff(settings.TelegramEnabled)}   Telegram-бот: отчёт за день, /status");
        Console.WriteLine($"telegram-token   {TokenState(settings)}");
        Console.WriteLine($"telegram-chat    {(settings.TelegramChatId is { } chat ? chat.ToString(CultureInfo.InvariantCulture) : "не задан")}");
        Console.WriteLine($"telegram-time    {settings.TelegramReportTime}   во сколько присылать отчёт");
        Console.WriteLine();
        Console.WriteLine("Пример: devmode settings break off");
        return 0;

        static string OnOff(bool value) => value ? "вкл " : "выкл";

        // Сам токен никогда не показываем: только задан он или нет.
        static string TokenState(DevModeSettings s) =>
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DevModeSettings.TelegramTokenVariable))
                ? $"задан в переменной {DevModeSettings.TelegramTokenVariable} (скрыт)"
                : s.TelegramToken is null ? "не задан" : "задан (скрыт)";
    }

    public static int Wsl(DevModeHost host, string[] args, bool dryRun)
    {
        var sub = args.Length > 0 ? args[0].ToLowerInvariant() : "show";
        var recommended = WslConfigEditor.Recommend(host.Metrics.GetMemoryStatus().TotalBytes);
        switch (sub)
        {
            case "limit":
                var size = args.Length > 1 ? args[1].ToUpperInvariant() : recommended;
                if (!WslConfigEditor.IsValidSize(size))
                {
                    throw new InvalidOperationException($"Размер «{args[1]}» не подходит. Пример: devmode wsl limit 3GB");
                }

                var result = host.Wsl.Apply(size, autoReclaim: true, dryRun);
                Console.WriteLine($"Лимит памяти WSL и Docker: {result.OldMemory ?? "не задан (до половины памяти)"} → {result.NewMemory}");
                if (dryRun)
                {
                    Console.WriteLine();
                    Console.WriteLine(result.NewText);
                    Console.WriteLine("Пробный прогон: файл .wslconfig не изменён.");
                    return 0;
                }

                Console.WriteLine(result.Changed
                    ? $"Готово. Копия прежнего файла: {host.Wsl.BackupPath}"
                    : "Лимит уже такой, ничего не изменено.");
                Console.WriteLine("Чтобы лимит заработал, закрой Docker Desktop и выполни: wsl --shutdown");
                Console.WriteLine("Вернуть как было: devmode wsl undo");
                return 0;

            case "undo":
                Console.WriteLine(host.Wsl.Undo()
                    ? "Файл .wslconfig возвращён как был. Применится после: wsl --shutdown"
                    : "Копии нет: DevMode не менял .wslconfig.");
                return 0;

            default:
                Console.WriteLine($"Сейчас: {host.Wsl.Current ?? "лимит не задан, WSL и Docker могут занять до половины памяти"}");
                Console.WriteLine($"Совет для этого ноутбука: {recommended}");
                Console.WriteLine($"Поставить: devmode wsl limit {recommended} (сначала можно с --dry-run)");
                return 0;
        }
    }

    public static int Week(DevModeHost host)
    {
        Console.WriteLine(WeeklyMemoryReport.Text(host.Week()));
        Console.WriteLine();
        Console.WriteLine($"График в SVG: {host.SaveWeekSvg()}");
        return 0;
    }

    public static int Project(DevModeHost host, string profileId)
    {
        var profile = FindProfile(host, profileId);
        if (profile.Projects.Count == 0)
        {
            Console.WriteLine($"В профиле «{profile.Id}» нет проектов. Пример раздела \"projects\" — в profiles/dev.json и README.");
            return 0;
        }

        var enabled = host.Settings.Load().ProjectProfilesEnabled;
        var titles = new WindowsEditorWindows().GetEditorTitles();
        var project = ProjectDetector.Detect(profile.Projects, titles);
        Console.WriteLine($"Профили под проект: {(enabled ? "включены" : "выключены (включить: devmode settings projects on)")}");
        Console.WriteLine($"Окна редакторов: {(titles.Count == 0 ? "не найдены" : string.Join(" | ", titles.Take(5)))}");
        if (project is null)
        {
            Console.WriteLine($"Проект не узнан. Известные: {string.Join(", ", profile.Projects.Select(p => p.Name))}");
            return 0;
        }

        Console.WriteLine($"Проект: {project.Name}");
        Console.WriteLine($"  не трогаем: {string.Join(", ", project.Allow)}");
        if (project.Suspend.Count > 0)
        {
            Console.WriteLine($"  усыпляем: {string.Join(", ", project.Suspend)}");
        }

        if (project.KeepServices.Count > 0)
        {
            Console.WriteLine($"  не останавливаем службы: {string.Join(", ", project.KeepServices)}");
        }

        return 0;
    }

    public static int TelegramTest(DevModeHost host)
    {
        var settings = host.Settings.Load();
        var token = settings.ResolveTelegramToken();
        if (!TelegramTokenFormat.IsValid(token))
        {
            throw new InvalidOperationException("Токен не задан или записан неверно. Шаги — в README, раздел «Telegram-бот».");
        }

        if (settings.TelegramChatId is not { } chat)
        {
            throw new InvalidOperationException("Не задан chat id. Напиши боту /start — он пришлёт команду с твоим chat id.");
        }

        try
        {
            var gateway = new DevMode.Infrastructure.Telegram.TelegramBotGateway(token!);
            gateway.SendAsync(chat, "DevMode на связи. Бот настроен правильно.", CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex) when (ex is HttpRequestException or Telegram.Bot.Exceptions.ApiRequestException or TaskCanceledException)
        {
            throw new InvalidOperationException($"Telegram не принял сообщение: {SecretRedactor.Redact(ex.Message, token)}", ex);
        }

        Console.WriteLine(settings.TelegramEnabled
            ? "Сообщение отправлено. Проверь Telegram."
            : "Сообщение отправлено. Чтобы бот работал постоянно: devmode settings telegram on");
        return 0;
    }

    public static int Help()
    {
        Console.WriteLine("""
            DevMode — режим разработчика для Windows

              devmode status                       память, температура, текущий режим
              devmode top [--count 15]             кто ест память и процессор (по программам)
              devmode profiles                     список профилей
              devmode on <профиль> [--dry-run]     включить режим (с --dry-run только показать план)
              devmode off                          вернуть всё как было
              devmode explain <процесс> [профиль]  почему процесс тронут или нет, с разбором оценки
              devmode measure <профиль> [--seconds 30]  замер «до/после» с отчётом в Markdown
              devmode report [--days-ago 0]        отчёт за день: сколько памяти сэкономлено
              devmode startup list|disable|enable <имя>  автозагрузка, как в диспетчере задач
              devmode startup suggest|clean|undo   что убрать из автозагрузки, убрать (с --dry-run), вернуть
              devmode wsl [limit 3GB|undo] [--dry-run]  лимит памяти для WSL и Docker в .wslconfig
              devmode week                         график памяти за неделю и главные пожиратели
              devmode run [--cpu 70] [--mem 1536] -- <команда>  запуск с лимитами (как cgroups)
              devmode settings [<имя> <значение>]  напоминания, авто-режим, батарея, проекты, Telegram
              devmode project [профиль]            какой проект открыт в редакторе и что для него не трогаем
              devmode telegram test                проверить бота: прислать тестовое сообщение
            """);
        return 0;
    }

    private static MetricsAverage Sample(DevModeHost host, int seconds)
    {
        host.Metrics.Sample(); // первый снимок задаёт отсчёт для CPU
        var samples = new List<MetricsSample>();
        for (var i = 0; i < seconds; i++)
        {
            Thread.Sleep(TimeSpan.FromSeconds(1));
            samples.Add(host.Metrics.Sample());
        }

        return MetricsAverage.From(samples);
    }

    private static Profile FindProfile(DevModeHost host, string id) =>
        host.Profiles.Find(id) ?? throw new InvalidOperationException($"Профиль «{id}» не найден в {host.ProfilesDirectory}");

    private static string ActionPlannerName(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    private static string Where(StartupLocation location) => location switch
    {
        StartupLocation.CurrentUserRun => "пользователь",
        StartupLocation.LocalMachineRun => "все (админ)",
        _ => "папка",
    };

    private static string Describe(PlannedProcessAction action) => (action.Kind, action.Reason) switch
    {
        (_, DecisionReason.ProtectedBySystemList) => "системный процесс, не трогаем никогда",
        (_, DecisionReason.SystemSession) => "работает в системной сессии (служба), не трогаем",
        (_, DecisionReason.InProfileAllowList) => "в белом списке профиля",
        (_, DecisionReason.ChildOfAllowedProcess) => "дочерний процесс программы из белого списка",
        (_, DecisionReason.ForegroundWindow) => "окно сейчас в фокусе",
        (ProcessActionKind.Keep, DecisionReason.SmartScore) => "умный алгоритм оставляет: польза мала или программа тебе нужна",
        (ProcessActionKind.Suspend, _) => "будет усыплён, память освободится",
        (ProcessActionKind.Throttle, DecisionReason.BelowMemoryThreshold) => "маленький, только ограничим",
        (ProcessActionKind.Throttle, _) => "будет работать в режиме эффективности",
        _ => "оставляем как есть",
    };

    private static string Mb(long bytes) => (bytes / 1024d / 1024d).ToString("N0", CultureInfo.CurrentCulture) + " МБ";
}
