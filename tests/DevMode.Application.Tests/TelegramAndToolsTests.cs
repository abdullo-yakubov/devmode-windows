using System.Xml.Linq;
using DevMode.Application;
using DevMode.Domain;
using static DevMode.Application.Tests.Rig;

namespace DevMode.Application.Tests;

public sealed class TelegramBotTests
{
    private const long Me = 555001;
    private const long Stranger = 777002;
    private const string Token = "123456789:fake_token_for_tests_only_000000000";

    private static readonly AgentResponse Status = new(true, "ok", "dev", false, 71.4, 2240, 63.2, false, false, 1500, ["dev"], [])
    {
        ActiveProject = "FAIZA",
    };

    private static TelegramCommandHandler Commands() => new(() => Status, () => "отчёт за сегодня", () => "график за неделю");

    [Fact]
    public void Stranger_only_learns_their_own_chat_id_from_start()
    {
        var reply = Commands().Handle(new TelegramIncoming(1, Stranger, "/start"), allowedChatId: Me);

        Assert.Contains("777002", reply);
        Assert.Contains("devmode settings telegram-chat 777002", reply);
        Assert.Null(Commands().Handle(new TelegramIncoming(2, Stranger, "/status"), Me));
        Assert.Null(Commands().Handle(new TelegramIncoming(3, Stranger, "/report"), Me));
    }

    [Fact]
    public void Owner_gets_status_report_and_week()
    {
        var commands = Commands();

        var status = commands.Handle(new TelegramIncoming(1, Me, "/status@MyDevModeBot"), Me);
        Assert.Contains("dev · FAIZA", status);
        Assert.Contains("71%", status);
        Assert.Contains("63 °C", status);
        Assert.Equal("отчёт за сегодня", commands.Handle(new TelegramIncoming(2, Me, "/report"), Me));
        Assert.Equal("график за неделю", commands.Handle(new TelegramIncoming(3, Me, "/week"), Me));
        Assert.Contains("/help", commands.Handle(new TelegramIncoming(4, Me, "/unknown"), Me));
        Assert.Null(commands.Handle(new TelegramIncoming(5, Me, "просто текст"), Me));
    }

    [Fact]
    public async Task Poll_answers_messages_and_moves_the_offset()
    {
        var telegram = new FakeTelegram();
        telegram.Incoming.Enqueue([new TelegramIncoming(41, Me, "/report"), new TelegramIncoming(42, Stranger, "/status")]);
        var bot = new TelegramBot(Commands(), _ => "день", new InMemoryReportMarks());

        var handled = await bot.PollOnceAsync(telegram, Me, null, new DateTime(2026, 12, 24, 10, 0, 0), TimeSpan.Zero, default);
        await bot.PollOnceAsync(telegram, Me, null, new DateTime(2026, 12, 24, 10, 1, 0), TimeSpan.Zero, default);

        Assert.Equal(2, handled);
        Assert.Equal([(Me, "отчёт за сегодня")], telegram.Sent); // чужой /status проигнорирован
        Assert.Equal([0, 43], telegram.Offsets);
    }

    [Fact]
    public async Task Daily_report_is_sent_once_after_the_set_time()
    {
        var telegram = new FakeTelegram();
        var marks = new InMemoryReportMarks();
        var bot = new TelegramBot(Commands(), day => $"отчёт {day:dd.MM}", marks);
        var at = new TimeOnly(21, 0);

        await bot.PollOnceAsync(telegram, Me, at, new DateTime(2026, 12, 24, 20, 59, 0), TimeSpan.Zero, default);
        Assert.Empty(telegram.Sent);

        await bot.PollOnceAsync(telegram, Me, at, new DateTime(2026, 12, 24, 21, 0, 5), TimeSpan.Zero, default);
        await bot.PollOnceAsync(telegram, Me, at, new DateTime(2026, 12, 24, 22, 0, 0), TimeSpan.Zero, default);

        Assert.Equal([(Me, "отчёт 24.12")], telegram.Sent);
        Assert.Equal(new DateOnly(2026, 12, 24), marks.Last);
    }

    [Fact]
    public async Task Without_chat_id_no_report_is_sent()
    {
        var telegram = new FakeTelegram();
        var bot = new TelegramBot(Commands(), _ => "день", new InMemoryReportMarks());

        await bot.PollOnceAsync(telegram, null, new TimeOnly(0, 0), new DateTime(2026, 12, 24, 23, 0, 0), TimeSpan.Zero, default);

        Assert.Empty(telegram.Sent);
    }

    [Fact]
    public void Token_never_reaches_the_log()
    {
        var message = $"Request to https://api.telegram.org/bot{Token}/getUpdates failed";

        Assert.DoesNotContain(Token, SecretRedactor.Redact(message, Token));
        Assert.Contains("***", SecretRedactor.Redact(message, Token));
    }

    [Theory]
    [InlineData(Token, true)]
    [InlineData("123:short", false)]
    [InlineData("bot123456789:fake_token_for_tests_only_000000000", false)]
    [InlineData(null, false)]
    public void Checks_token_format(string? token, bool valid) => Assert.Equal(valid, TelegramTokenFormat.IsValid(token));

    [Fact]
    public void Report_date_survives_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"devmode-mark-{Guid.NewGuid():N}.txt");
        try
        {
            new FileReportMarkStore(path).Save(new DateOnly(2026, 12, 24));
            Assert.Equal(new DateOnly(2026, 12, 24), new FileReportMarkStore(path).Load());
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public sealed class StartupCleanupTests
{
    private static StartupEntry Entry(string name, StartupLocation where = StartupLocation.CurrentUserRun, bool enabled = true) =>
        new(name, $@"C:\Apps\{name}.exe", where, enabled);

    [Fact]
    public void Advises_by_name_and_command()
    {
        var advice = StartupAdvisor.Advise([Entry("SecurityHealth"), Entry("Spotify"), Entry("MyTool"), new("Updater", @"C:\Adobe\agc.exe", StartupLocation.CurrentUserRun, true)]);

        Assert.Equal(StartupVerdict.Suggest, advice.Single(a => a.Entry.Name == "Spotify").Verdict);
        Assert.Equal(StartupVerdict.Suggest, advice.Single(a => a.Entry.Name == "Updater").Verdict);
        Assert.Equal(StartupVerdict.Keep, advice.Single(a => a.Entry.Name == "SecurityHealth").Verdict);
        Assert.Equal(StartupVerdict.Unknown, advice.Single(a => a.Entry.Name == "MyTool").Verdict);
        Assert.Equal(StartupVerdict.Suggest, advice[0].Verdict); // предложения первыми
    }

    [Fact]
    public void Dry_run_changes_nothing()
    {
        var startup = new FakeStartup(Entry("Spotify"), Entry("Discord"));
        var log = new InMemoryStartupLog();

        var result = new StartupCleaner(startup, log, isElevated: false).Clean(dryRun: true);

        Assert.Equal(2, result.Disabled.Count);
        Assert.Empty(startup.Log);
        Assert.Empty(log.Items);
    }

    [Fact]
    public void Clean_writes_the_journal_first_and_skips_machine_wide_entries_without_admin()
    {
        var startup = new FakeStartup(Entry("Spotify"), Entry("Teams", StartupLocation.LocalMachineRun), Entry("Realtek Audio"), Entry("Steam", enabled: false));
        var log = new InMemoryStartupLog();
        startup.OnSet = e => Assert.Contains(log.Items, logged => logged.Name == e.Name); // журнал раньше изменения

        var result = new StartupCleaner(startup, log, isElevated: false).Clean(dryRun: false);

        Assert.Equal(["disable Spotify"], startup.Log);
        Assert.Single(result.Skipped);
        Assert.Equal(["Spotify"], log.Items.Select(e => e.Name));
    }

    [Fact]
    public void Undo_turns_back_on_only_what_devmode_turned_off()
    {
        var startup = new FakeStartup(Entry("Spotify"), Entry("Discord", enabled: false));
        var log = new InMemoryStartupLog();
        var cleaner = new StartupCleaner(startup, log, isElevated: true);
        cleaner.Clean(dryRun: false);
        startup.OnSet = null;

        var restored = cleaner.Undo();

        Assert.Equal(1, restored);
        Assert.True(startup.List().Single(e => e.Name == "Spotify").Enabled);
        Assert.False(startup.List().Single(e => e.Name == "Discord").Enabled); // выключал ты сам — не трогаем
        Assert.Empty(log.Items);
    }
}

public sealed class WslLimitTests
{
    private const long Gb = 1024L * 1024 * 1024;

    [Theory]
    [InlineData(8, "3GB")]
    [InlineData(7.7, "3GB")]
    [InlineData(16, "6GB")]
    [InlineData(4, "2GB")]
    public void Recommends_a_limit_for_this_much_memory(double totalGb, string expected) =>
        Assert.Equal(expected, WslConfigEditor.Recommend((long)(totalGb * Gb)));

    [Fact]
    public void Creates_sections_in_an_empty_file()
    {
        var text = WslConfigEditor.SetMemory(null, "3GB", autoReclaim: true);

        Assert.Equal("[wsl2]\r\nmemory=3GB\r\n\r\n[experimental]\r\nautoMemoryReclaim=gradual\r\n", text);
        Assert.Equal("3GB", WslConfigEditor.GetMemory(text));
    }

    [Fact]
    public void Replaces_memory_and_keeps_everything_else()
    {
        const string Existing = "# мой файл\n[wsl2]\nprocessors=4\nmemory = 6GB # старое\nswap=0\n\n[user]\ndefault=yakubov\n";

        var text = WslConfigEditor.SetMemory(Existing, "3GB", autoReclaim: false);

        Assert.Contains("# мой файл", text);
        Assert.Contains("processors=4", text);
        Assert.Contains("swap=0", text);
        Assert.Contains("default=yakubov", text);
        Assert.Contains("memory=3GB", text);
        Assert.DoesNotContain("6GB", text);
        Assert.DoesNotContain("experimental", text);
    }

    [Theory]
    [InlineData("3GB", true)]
    [InlineData("3072MB", true)]
    [InlineData("3 GB", false)]
    [InlineData("0GB", false)]
    [InlineData("3TB", false)]
    public void Validates_size(string size, bool valid) => Assert.Equal(valid, WslConfigEditor.IsValidSize(size));

    [Fact]
    public void Apply_backs_up_and_undo_restores_the_original_file()
    {
        var dir = Directory.CreateTempSubdirectory("devmode-wsl-");
        try
        {
            var config = Path.Combine(dir.FullName, ".wslconfig");
            File.WriteAllText(config, "[wsl2]\nprocessors=4\n");
            var limiter = new WslLimiter(config);

            var dry = limiter.Apply("3GB", autoReclaim: true, dryRun: true);
            Assert.True(dry.Changed);
            Assert.Equal("[wsl2]\nprocessors=4\n", File.ReadAllText(config)); // пробный прогон не пишет

            limiter.Apply("3GB", autoReclaim: true, dryRun: false);
            limiter.Apply("2GB", autoReclaim: true, dryRun: false); // вторая правка не затирает копию оригинала
            Assert.Equal("2GB", limiter.Current);

            Assert.True(limiter.Undo());
            Assert.Equal("[wsl2]\nprocessors=4\n", File.ReadAllText(config));
            Assert.False(File.Exists(limiter.BackupPath));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void Undo_removes_the_file_if_there_was_none()
    {
        var dir = Directory.CreateTempSubdirectory("devmode-wsl-");
        try
        {
            var limiter = new WslLimiter(Path.Combine(dir.FullName, ".wslconfig"));
            Assert.False(limiter.Undo());

            limiter.Apply("3GB", autoReclaim: false, dryRun: false);
            Assert.True(limiter.Undo());

            Assert.False(File.Exists(Path.Combine(dir.FullName, ".wslconfig")));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}

public sealed class WeeklyMemoryTests
{
    private static MemorySample Sample(int daysAgo, double used, params (string App, long Mb)[] top) =>
        new(Now.AddDays(-daysAgo), used, top.ToDictionary(t => t.App, t => t.Mb));

    [Fact]
    public void Builds_seven_days_with_gaps_and_top_consumers()
    {
        var samples = new[]
        {
            Sample(0, 80, ("chrome", 1500), ("Code", 900)),
            Sample(0, 90, ("chrome", 1700), ("vmmem", 2000)),
            Sample(2, 60, ("Code", 800)),
            Sample(9, 99, ("old", 9999)), // старше недели — не считается
        };

        var week = WeeklyMemoryReport.Build(samples, DateOnly.FromDateTime(Now.UtcDateTime), TimeZoneInfo.Utc);

        Assert.Equal(7, week.Days.Count);
        var today = week.Days[^1];
        Assert.Equal(85, today.AverageUsedPercent);
        Assert.Equal(90, today.PeakUsedPercent);
        Assert.Equal("chrome", today.TopApp);
        Assert.Null(week.Days[^2].AverageUsedPercent);
        Assert.Equal(60, week.Days[^3].AverageUsedPercent);
        Assert.Equal("chrome", week.TopApps[0].App);
        Assert.DoesNotContain(week.TopApps, t => t.App == "old");
    }

    [Fact]
    public void Text_and_svg_are_readable()
    {
        var week = WeeklyMemoryReport.Build([Sample(0, 72, ("R&D <tool>", 700))], DateOnly.FromDateTime(Now.UtcDateTime), TimeZoneInfo.Utc);

        var text = WeeklyMemoryReport.Text(week);
        Assert.Contains("нет замеров", text);
        Assert.Contains("72%", text);
        Assert.Contains("R&D <tool>", text);

        var svg = XDocument.Parse(WeeklyMemoryReport.Svg(week)); // корректный XML, спецсимволы экранированы
        Assert.Equal("svg", svg.Root!.Name.LocalName);
    }

    [Fact]
    public void Sample_groups_processes_and_skips_system_ones()
    {
        var processes = new[]
        {
            Proc(1, "chrome", megabytes: 300), Proc(2, "chrome", megabytes: 200),
            Proc(3, "MsMpEng", megabytes: 900, session: 0),
            Proc(4, "Code", megabytes: 400),
        };

        var sample = WeeklyMemoryReport.Sample(processes, new MemoryStatus(8 * 1024L * 1024 * 1024, 2 * 1024L * 1024 * 1024), Now);

        Assert.Equal(500, sample.TopMegabytes["chrome"]);
        Assert.False(sample.TopMegabytes.ContainsKey("MsMpEng"));
        Assert.Equal(75, sample.UsedPercent);
    }

    [Fact]
    public void History_store_keeps_only_recent_samples()
    {
        var path = Path.Combine(Path.GetTempPath(), $"devmode-history-{Guid.NewGuid():N}.json");
        var clock = new FakeClock(Now);
        try
        {
            var store = new JsonMemoryHistoryStore(path, clock);
            store.Append(Sample(0, 50));
            clock.Advance(TimeSpan.FromDays(9));
            store.Append(new MemorySample(clock.GetUtcNow(), 60, []));

            Assert.Equal([60d], store.Load().Select(s => s.UsedPercent));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
