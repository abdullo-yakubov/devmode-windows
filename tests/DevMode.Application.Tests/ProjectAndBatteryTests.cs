using DevMode.Application;
using DevMode.Domain;
using static DevMode.Application.Tests.Rig;

namespace DevMode.Application.Tests;

public sealed class ProjectProfileTests
{
    private static readonly ProjectRule Faiza = new()
    {
        Name = "FAIZA",
        Match = ["faiza"],
        Allow = ["postgres", "chrome"],
        Suspend = ["Telegram.exe"],
        KeepServices = ["WSearch"],
    };

    private static readonly Profile Dev = new()
    {
        Id = "dev",
        DisplayName = "Разработка",
        Allow = ["Code", "Telegram"],
        Throttle = ["chrome", "firefox"],
        Suspend = ["postgres"],
        DefaultAction = ProcessActionKind.Suspend,
        StopServices = ["SysMain", "WSearch"],
        Projects = [Faiza],
    };

    [Fact]
    public void Detects_project_by_editor_window_title_ignoring_case()
    {
        Assert.Same(Faiza, ProjectDetector.Detect([Faiza], ["Program.cs - FAIZA - Visual Studio Code"]));
        Assert.Null(ProjectDetector.Detect([Faiza], ["Program.cs - DentalLocal - Visual Studio Code"]));
    }

    [Fact]
    public void Empty_match_words_never_match_every_window()
    {
        var broken = new ProjectRule { Name = "broken", Match = ["", "  "] };

        Assert.Null(ProjectDetector.Detect([broken], ["Program.cs - FAIZA - Visual Studio Code"]));
    }

    [Fact]
    public void Project_rules_win_over_profile_lists()
    {
        var effective = Dev.WithProject(Faiza);

        Assert.Equal("Разработка · FAIZA", effective.DisplayName);
        Assert.Contains("postgres", effective.Allow);
        Assert.DoesNotContain("postgres", effective.Suspend);      // проекту нужна база
        Assert.DoesNotContain("chrome", effective.Throttle);       // и браузер для Swagger
        Assert.Contains("firefox", effective.Throttle);
        Assert.DoesNotContain("Telegram", effective.Allow);        // а мессенджер ему мешает
        Assert.Contains("Telegram.exe", effective.Suspend);
        Assert.Equal(["SysMain"], effective.StopServices);
        Assert.Empty(effective.Projects);
    }

    [Fact]
    public void Mode_keeps_what_the_open_project_needs_and_remembers_the_project()
    {
        var rig = new Rig();
        rig.Processes.Add(Proc(1, "Code"), Now);
        rig.Processes.Add(Proc(2, "postgres"), Now);
        rig.Processes.Add(Proc(3, "Spotify"), Now);
        rig.Windows.Titles.Add("Program.cs - FAIZA - Visual Studio Code");
        var modes = rig.CreateModesWithProjects();

        modes.Apply(Dev);

        Assert.Contains("suspend 3", rig.Controller.Log);
        Assert.DoesNotContain("suspend 2", rig.Controller.Log);
        Assert.Equal("FAIZA", rig.Journal.Load()!.ProjectName);

        modes.Rollback();
        Assert.Equal("FAIZA", rig.Stats.Items.Single().ProjectName);
    }

    [Fact]
    public void Project_rules_are_ignored_while_the_setting_is_off()
    {
        var rig = new Rig();
        rig.Processes.Add(Proc(2, "postgres"), Now);
        rig.Windows.Titles.Add("FAIZA - Microsoft Visual Studio");

        rig.CreateModesWithProjects(enabled: false).Apply(Dev);

        Assert.Contains("suspend 2", rig.Controller.Log);
        Assert.Null(rig.Journal.Load()!.ProjectName);
    }
}

public sealed class BatteryModeTests
{
    private static readonly Profile Battery = new() { Id = "battery", DisplayName = "Батарея" };
    private static readonly PowerStatus OnBattery = new(PowerLine.Battery, 64);
    private static readonly PowerStatus OnCharger = new(PowerLine.Charger, 64);
    private readonly FakeClock _clock = new(Now);

    [Fact]
    public void Starts_only_after_thirty_seconds_on_battery()
    {
        var battery = new BatteryModeDecider(_clock);

        Assert.IsType<AutoModeAction.Nothing>(battery.Next(OnBattery, Battery, active: null));
        _clock.Advance(TimeSpan.FromSeconds(20));
        Assert.IsType<AutoModeAction.Nothing>(battery.Next(OnBattery, Battery, null));
        _clock.Advance(TimeSpan.FromSeconds(10));

        var start = Assert.IsType<AutoModeAction.Start>(battery.Next(OnBattery, Battery, null));
        Assert.Same(Battery, start.Profile);
    }

    [Fact]
    public void A_wiggled_cable_does_not_start_the_mode()
    {
        var battery = new BatteryModeDecider(_clock);
        battery.Next(OnBattery, Battery, null);
        _clock.Advance(TimeSpan.FromSeconds(20));
        battery.Next(OnCharger, Battery, null);
        _clock.Advance(TimeSpan.FromSeconds(20));

        Assert.IsType<AutoModeAction.Nothing>(battery.Next(OnBattery, Battery, null));
    }

    [Fact]
    public void Stops_its_own_session_when_the_charger_returns()
    {
        var battery = new BatteryModeDecider(_clock);
        var session = new JournalSession { ProfileId = "battery", AutoStarted = true, StartReason = SessionStartReason.Battery };

        Assert.IsType<AutoModeAction.Nothing>(battery.Next(OnBattery, Battery, session));
        Assert.IsType<AutoModeAction.Stop>(battery.Next(OnCharger, Battery, session));
    }

    [Fact]
    public void Never_stacks_on_or_stops_a_manual_or_auto_mode()
    {
        var battery = new BatteryModeDecider(_clock);
        var manual = new JournalSession { ProfileId = "dev" };
        var auto = new JournalSession { ProfileId = "dev", AutoStarted = true, StartReason = SessionStartReason.AutoMode };
        battery.Next(OnBattery, Battery, manual);
        _clock.Advance(TimeSpan.FromMinutes(5));

        Assert.IsType<AutoModeAction.Nothing>(battery.Next(OnBattery, Battery, manual));
        Assert.IsType<AutoModeAction.Nothing>(battery.Next(OnBattery, Battery, auto));
        Assert.IsType<AutoModeAction.Nothing>(battery.Next(OnCharger, Battery, manual));
        Assert.IsType<AutoModeAction.Nothing>(battery.Next(OnCharger, Battery, auto));
    }

    [Fact]
    public void After_manual_off_waits_until_the_laptop_has_been_on_the_charger()
    {
        var battery = new BatteryModeDecider(_clock);
        battery.Next(OnBattery, Battery, null);
        _clock.Advance(TimeSpan.FromMinutes(1));
        battery.SuppressUntilCharger();

        _clock.Advance(TimeSpan.FromMinutes(10));
        Assert.IsType<AutoModeAction.Nothing>(battery.Next(OnBattery, Battery, null));

        battery.Next(OnCharger, Battery, null);
        battery.Next(OnBattery, Battery, null);
        _clock.Advance(TimeSpan.FromSeconds(30));
        Assert.IsType<AutoModeAction.Start>(battery.Next(OnBattery, Battery, null));
    }

    [Fact]
    public void Desktop_without_battery_or_missing_profile_does_nothing()
    {
        var battery = new BatteryModeDecider(_clock);
        var unknown = new PowerStatus(PowerLine.Unknown, null);
        battery.Next(OnBattery, null, null);
        _clock.Advance(TimeSpan.FromMinutes(1));

        Assert.IsType<AutoModeAction.Nothing>(battery.Next(OnBattery, null, null));
        Assert.IsType<AutoModeAction.Nothing>(battery.Next(unknown, Battery, null));
        var session = new JournalSession { ProfileId = "battery", AutoStarted = true, StartReason = SessionStartReason.Battery };
        Assert.IsType<AutoModeAction.Nothing>(battery.Next(unknown, Battery, session)); // не знаем — не трогаем
    }

    [Fact]
    public void Auto_mode_never_stops_a_battery_session()
    {
        var auto = new AutoModeDecider(_clock);
        var dev = new Profile { Id = "dev", DisplayName = "Разработка", AutoStartOn = ["Code"] };
        auto.Next([Proc(1, "Code")], [dev], null);
        var session = new JournalSession { ProfileId = "battery", AutoStarted = true, StartReason = SessionStartReason.Battery };
        _clock.Advance(TimeSpan.FromMinutes(5));

        Assert.IsType<AutoModeAction.Nothing>(auto.Next([], [dev], session));
    }

    [Fact]
    public void Battery_session_is_recorded_and_manual_off_suppresses_it()
    {
        var rig = new Rig();
        var modes = rig.CreateModes();
        var battery = new BatteryModeDecider(rig.Clock);
        var handler = new AgentRequestHandler(modes, new InMemoryProfiles(Battery), rig.Metrics, new FixedTemperature(null),
            rig.Stats, new AutoModeDecider(rig.Clock), new AgentEvents(), rig.Clock, battery);

        modes.Apply(Battery, SessionStartReason.Battery);
        var status = handler.Status("ok");
        Assert.True(status.ActiveIsBattery);
        Assert.False(status.ActiveIsAuto);

        handler.Handle(new AgentRequest("off"));
        battery.Next(OnBattery, Battery, null);
        rig.Clock.Advance(TimeSpan.FromMinutes(5));

        Assert.IsType<AutoModeAction.Nothing>(battery.Next(OnBattery, Battery, null));
        Assert.Equal(SessionStartReason.Battery, rig.Stats.Items.Single().StartReason);
    }

    [Fact]
    public void Daily_text_report_says_who_started_each_session()
    {
        var stats = new List<SessionStat>
        {
            new("battery", Now, Now.AddMinutes(40), 600L << 20, 4, true) { StartReason = SessionStartReason.Battery },
            new("dev", Now.AddHours(1), Now.AddHours(2), 900L << 20, 3, false) { ProjectName = "FAIZA" },
        };

        var text = ReportBuilder.DailyText(stats, DateOnly.FromDateTime(Now.UtcDateTime), TimeZoneInfo.Utc);

        Assert.Contains("от батареи", text);
        Assert.Contains("dev · FAIZA", text);
        Assert.Contains("вручную", text);
        Assert.DoesNotContain("|", text); // в Telegram таблицы не показываются
    }
}

public sealed class NewSettingsTests
{
    [Fact]
    public void New_automatic_features_are_off_by_default()
    {
        var settings = new DevModeSettings();

        Assert.False(settings.ProjectProfilesEnabled);
        Assert.False(settings.BatteryModeEnabled);
        Assert.False(settings.TelegramEnabled);
        Assert.True(settings.NotifyBattery);
        Assert.Null(settings.TelegramToken);
        Assert.Equal(new TimeOnly(21, 0), settings.ParseReportTime());
    }

    [Theory]
    [InlineData("projects", "on")]
    [InlineData("battery", "вкл")]
    [InlineData("battery-notify", "off")]
    [InlineData("battery-profile", "quiet")]
    [InlineData("telegram", "on")]
    [InlineData("telegram-chat", "-1001234567")]
    [InlineData("telegram-time", "8:30")]
    [InlineData("telegram-token", "123456789:fake_token_for_tests_only_000000000")]
    public void Accepts_new_settings(string name, string value) => Assert.True(new DevModeSettings().TrySet(name, value));

    [Theory]
    [InlineData("telegram-token", "не токен")]
    [InlineData("telegram-chat", "abc")]
    [InlineData("telegram-time", "25:00")]
    [InlineData("battery", "maybe")]
    public void Rejects_wrong_values(string name, string value) => Assert.False(new DevModeSettings().TrySet(name, value));

    [Fact]
    public void Token_can_be_removed()
    {
        var settings = new DevModeSettings { TelegramToken = "123456789:fake_token_for_tests_only_000000000" };

        Assert.True(settings.TrySet("telegram-token", "-"));
        Assert.Null(settings.TelegramToken);
    }
}
