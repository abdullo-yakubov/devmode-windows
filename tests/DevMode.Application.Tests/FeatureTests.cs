using DevMode.Application;
using DevMode.Domain;
using static DevMode.Application.Tests.Rig;

namespace DevMode.Application.Tests;

public sealed class AutoModeTests
{
    private readonly FakeClock _clock = new(Now);
    private static readonly Profile Dev = new() { Id = "dev", DisplayName = "Разработка", AutoStartOn = ["Code.exe"] };

    [Fact]
    public void Starts_when_trigger_appears_and_stops_two_minutes_after_it_closes()
    {
        var auto = new AutoModeDecider(_clock);

        Assert.IsType<AutoModeAction.Start>(auto.Next([Proc(1, "Code")], [Dev], active: null));

        var session = new JournalSession { ProfileId = "dev", AutoStarted = true, SessionId = Guid.NewGuid() };
        Assert.IsType<AutoModeAction.Nothing>(auto.Next([], [Dev], session)); // только что закрыли

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.IsType<AutoModeAction.Nothing>(auto.Next([], [Dev], session)); // перезапуск VS Code не мигает режимом

        _clock.Advance(TimeSpan.FromMinutes(1));
        Assert.IsType<AutoModeAction.Stop>(auto.Next([], [Dev], session));
    }

    [Fact]
    public void Never_stops_a_mode_you_started_manually()
    {
        var auto = new AutoModeDecider(_clock);
        auto.Next([Proc(1, "Code")], [Dev], null);
        _clock.Advance(TimeSpan.FromMinutes(10));

        var manual = new JournalSession { ProfileId = "dev", AutoStarted = false };

        Assert.IsType<AutoModeAction.Nothing>(auto.Next([], [Dev], manual));
    }

    [Fact]
    public void Manual_off_is_respected_until_trigger_restarts()
    {
        var auto = new AutoModeDecider(_clock);
        auto.SuppressUntilTriggerRestarts("dev");

        Assert.IsType<AutoModeAction.Nothing>(auto.Next([Proc(1, "Code")], [Dev], null));
        auto.Next([], [Dev], null); // закрыл VS Code
        Assert.IsType<AutoModeAction.Start>(auto.Next([Proc(2, "Code")], [Dev], null)); // открыл снова
    }
}

public sealed class BreakReminderTests
{
    [Fact]
    public void Reminds_after_limit_and_resets_after_a_real_break()
    {
        var clock = new FakeClock(Now);
        var reminder = new BreakReminder(clock);
        var limit = TimeSpan.FromHours(2);

        Assert.False(reminder.Tick(TimeSpan.Zero, limit));
        clock.Advance(TimeSpan.FromHours(2));
        Assert.True(reminder.Tick(TimeSpan.Zero, limit));
        Assert.False(reminder.Tick(TimeSpan.Zero, limit)); // не повторяем сразу

        Assert.False(reminder.Tick(TimeSpan.FromMinutes(6), limit)); // отошёл на 6 минут
        clock.Advance(TimeSpan.FromMinutes(30));
        Assert.False(reminder.Tick(TimeSpan.Zero, limit)); // отсчёт начался заново
    }
}

public sealed class SettingsTests
{
    [Theory]
    [InlineData("break", "off")]
    [InlineData("overheat", "выкл")]
    [InlineData("lowmemory", "0")]
    public void Each_reminder_can_be_switched_off_separately(string name, string value)
    {
        var settings = new DevModeSettings();

        Assert.True(settings.TrySet(name, value));
        Assert.Equal(name != "break", settings.NotifyBreak);
    }

    [Fact]
    public void Invalid_values_are_rejected()
    {
        var settings = new DevModeSettings();

        Assert.False(settings.TrySet("break", "maybe"));
        Assert.False(settings.TrySet("break-minutes", "1"));
        Assert.False(settings.TrySet("hotkey", "D"));
    }

    [Fact]
    public void Settings_survive_save_and_load()
    {
        var path = Path.Combine(Path.GetTempPath(), $"devmode-settings-{Guid.NewGuid():N}.json");
        var store = new SettingsStore(path);
        var settings = new DevModeSettings { NotifyBreak = false, BreakAfterMinutes = 90 };

        store.Save(settings);
        var loaded = store.Load();
        File.Delete(path);

        Assert.False(loaded.NotifyBreak);
        Assert.Equal(90, loaded.BreakAfterMinutes);
    }

    [Fact]
    public void Auto_mode_is_disabled_by_default()
    {
        Assert.False(new DevModeSettings().AutoModeEnabled);
    }

    [Fact]
    public void Invalid_settings_are_reported_without_overwriting_the_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"devmode-settings-{Guid.NewGuid():N}.json");
        const string invalid = "{";
        File.WriteAllText(path, invalid);
        var store = new SettingsStore(path);

        var settings = store.Load();

        Assert.False(settings.AutoModeEnabled);
        Assert.NotNull(store.LastLoadError);
        Assert.Throws<InvalidOperationException>(() => store.Save(settings));
        Assert.Equal(invalid, File.ReadAllText(path));
        File.Delete(path);
    }

    [Theory]
    [InlineData("Ctrl+Alt+D", 3u, 'D')]
    [InlineData("ctrl + shift + f5", 6u, 0x74)]
    [InlineData("Win+Alt+1", 9u, '1')]
    public void Hotkeys_are_parsed(string text, uint modifiers, int key)
    {
        Assert.True(HotkeyParser.TryParse(text, out var hotkey));
        Assert.Equal(new Hotkey(modifiers, (uint)key), hotkey);
    }
}

public sealed class StartupApprovedTests
{
    [Fact]
    public void Disabled_flag_round_trips()
    {
        var value = StartupApproved.Create(enabled: false, Now);

        Assert.Equal(12, value.Length);
        Assert.False(StartupApproved.IsEnabled(value));
        Assert.True(StartupApproved.IsEnabled(StartupApproved.Create(enabled: true, Now)));
    }

    [Theory]
    [InlineData(new byte[] { 0x06, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 0x07, 0, 0, 0 }, false)]
    public void Task_manager_values_are_understood(byte[] value, bool enabled) =>
        Assert.Equal(enabled, StartupApproved.IsEnabled(value));

    [Fact]
    public void Missing_flag_means_enabled() => Assert.True(StartupApproved.IsEnabled(null));
}

public sealed class ReportTests
{
    [Fact]
    public void Measurement_report_shows_freed_memory()
    {
        var before = new MetricsAverage(900, 7000, 12, 210, 30);
        var after = new MetricsAverage(2100, 6100, 6, 180, 30);

        var report = ReportBuilder.Measurement("Разработка", before, after, Now);

        Assert.Contains("освободил около", report, StringComparison.Ordinal);
        Assert.Contains("| Свободная память, МБ |", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Daily_report_lists_only_that_day()
    {
        var stats = new[]
        {
            new SessionStat("dev", Now, Now.AddHours(2), 1500L << 20, 6, true),
            new SessionStat("build", Now.AddDays(-1), Now.AddDays(-1).AddMinutes(20), 800L << 20, 9, false),
        };

        var report = ReportBuilder.Daily(stats, DateOnly.FromDateTime(Now.UtcDateTime), TimeZoneInfo.Utc);

        Assert.Contains("Сессий: 1", report, StringComparison.Ordinal);
        Assert.Contains("авто", report, StringComparison.Ordinal);
        Assert.DoesNotContain("build", report, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_day_says_so() =>
        Assert.Contains("не включался", ReportBuilder.Daily([], new DateOnly(2026, 12, 24), TimeZoneInfo.Utc), StringComparison.Ordinal);
}

public sealed class AgentTests
{
    private static readonly Profile Dev = new() { Id = "dev", DisplayName = "Разработка", Suspend = ["Telegram"] };

    private static (AgentRequestHandler Handler, Rig Rig, AgentEvents Events) Create(double? celsius = 50)
    {
        var rig = new Rig();
        var events = new AgentEvents();
        var handler = new AgentRequestHandler(rig.CreateModes(), new InMemoryProfiles(Dev), rig.Metrics,
            new FixedTemperature(celsius), rig.Stats, new AutoModeDecider(rig.Clock), events, rig.Clock);
        return (handler, rig, events);
    }

    [Fact]
    public void On_and_off_through_the_agent()
    {
        var (handler, rig, _) = Create();
        rig.Processes.Add(Proc(5, "Telegram", megabytes: 400), Now);

        var on = handler.Handle(new AgentRequest("on", "dev"));
        Assert.True(on.Ok);
        Assert.Equal("dev", on.ActiveProfile);

        var off = handler.Handle(new AgentRequest("off"));
        Assert.Null(off.ActiveProfile);
        Assert.Contains("resume 5", rig.Controller.Log);
    }

    [Fact]
    public void Agent_reports_incomplete_rollback_instead_of_claiming_success()
    {
        var rig = new Rig();
        rig.Services.States["SysMain"] = ServiceRunState.Running;
        var profile = new Profile { Id = "dev", DisplayName = "Разработка", StopServices = ["SysMain"] };
        var modes = rig.CreateModes();
        var handler = new AgentRequestHandler(modes, new InMemoryProfiles(profile), rig.Metrics,
            new FixedTemperature(50), rig.Stats, new AutoModeDecider(rig.Clock), new AgentEvents(), rig.Clock);
        handler.Handle(new AgentRequest("on", "dev"));
        rig.Services.OnStart = _ => throw new InvalidOperationException("temporary failure");

        var response = handler.Handle(new AgentRequest("off"));

        Assert.False(response.Ok);
        Assert.Equal("dev", response.ActiveProfile);
        Assert.Contains("Осталось восстановить", response.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_profile_is_an_error_not_a_crash()
    {
        var (handler, _, _) = Create();

        var response = handler.Handle(new AgentRequest("on", "nope"));

        Assert.False(response.Ok);
    }

    [Fact]
    public void Status_reports_low_memory_heat_and_pending_notifications_once()
    {
        var (handler, rig, events) = Create(celsius: 91);
        rig.Metrics.Available = rig.Metrics.Total / 10;
        events.Publish("Пора сделать перерыв");

        var first = handler.Handle(new AgentRequest("status"));
        var second = handler.Handle(new AgentRequest("status"));

        Assert.True(first.LowMemory);
        Assert.True(first.Hot);
        Assert.Equal(["Пора сделать перерыв"], first.Notifications);
        Assert.Empty(second.Notifications);
    }

    [Fact]
    public async Task Pipe_round_trip_works()
    {
        var (handler, _, _) = Create();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = AgentPipe.ServeOnceAsync(handler.Handle, cts.Token);

        var response = await AgentPipe.SendAsync(new AgentRequest("status"), TimeSpan.FromSeconds(5), cts.Token);
        await server;

        Assert.NotNull(response);
        Assert.True(response.Ok);
        Assert.Equal(["dev"], response.Profiles);
    }
}

public sealed class StorageTests
{
    [Fact]
    public void Usage_history_counts_switches_not_seconds()
    {
        var path = Path.Combine(Path.GetTempPath(), $"devmode-usage-{Guid.NewGuid():N}.json");
        var history = new JsonUsageHistory(path);

        history.RecordForeground("Code", "dev", Now);
        history.RecordForeground("Code", "dev", Now.AddSeconds(5)); // всё ещё в фокусе — не новое переключение
        history.RecordForeground("Telegram", "dev", Now.AddSeconds(10));
        history.RecordForeground("Code", "dev", Now.AddSeconds(15));

        var reloaded = new JsonUsageHistory(path).Get("code");
        File.Delete(path);

        Assert.NotNull(reloaded);
        Assert.Equal(2, reloaded.SwitchesByProfile["dev"]);
    }

    [Fact]
    public void Journal_file_round_trips()
    {
        var path = Path.Combine(Path.GetTempPath(), $"devmode-journal-{Guid.NewGuid():N}.json");
        var store = new FileJournalStore(path);
        var session = new JournalSession { ProfileId = "dev", AutoStarted = true };
        session.Entries.Add(new JournalEntry(ChangeKind.ProcessSuspended, "42", "Telegram", Now, null, Now));

        store.Save(session);
        var loaded = store.Load();
        store.Clear();

        Assert.NotNull(loaded);
        Assert.True(loaded.AutoStarted);
        Assert.Equal(session.SessionId, loaded.SessionId);
        Assert.Equal("Telegram", Assert.Single(loaded.Entries).TargetName);
        Assert.Null(store.Load());
    }

    [Fact]
    public void Shipped_profiles_are_valid_json()
    {
        var dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "profiles"));
        var profiles = new JsonProfileStore(dir).GetAll();

        Assert.Equal(["battery", "build", "call", "dev", "quiet", "study"], profiles.Select(p => p.Id));
        Assert.All(profiles, profile =>
        {
            Assert.NotNull(profile.Allow);
            Assert.NotNull(profile.Suspend);
            Assert.NotNull(profile.Throttle);
            Assert.NotNull(profile.StopServices);
            Assert.NotNull(profile.AutoStartOn);
        });
        Assert.True(profiles.Single(p => p.Id == "dev").Smart);
        Assert.Contains("Code", profiles.Single(p => p.Id == "dev").AutoStartOn);
        Assert.Equal("FAIZA", profiles.Single(p => p.Id == "dev").Projects.Single().Name);
        Assert.Equal(70, profiles.Single(p => p.Id == "battery").Power?.MaxProcessorStatePercent);
        Assert.Empty(profiles.Single(p => p.Id == "battery").AutoStartOn); // включается только от батареи
    }

    [Fact]
    public void Null_profile_lists_are_normalized_to_empty_lists()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"devmode-profiles-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "quiet.json"),
            """{"id":"quiet","displayName":"Тихий","allow":null,"suspend":null,"throttle":null,"stopServices":null,"autoStartOn":null}""");

        try
        {
            var profile = Assert.Single(new JsonProfileStore(dir).GetAll());

            Assert.Empty(profile.Allow);
            Assert.Empty(profile.Suspend);
            Assert.Empty(profile.Throttle);
            Assert.Empty(profile.StopServices);
            Assert.Empty(profile.AutoStartOn);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Stats_append_is_idempotent_for_a_journal_session()
    {
        var path = Path.Combine(Path.GetTempPath(), $"devmode-stats-{Guid.NewGuid():N}.json");
        var store = new JsonStatsStore(path, TimeProvider.System);
        var stat = new SessionStat("dev", Now, Now.AddMinutes(10), 1024, 1, false)
        {
            SessionId = Guid.NewGuid(),
        };

        store.Append(stat);
        store.Append(stat);
        var loaded = store.Load();
        File.Delete(path);

        Assert.Single(loaded);
    }
}
