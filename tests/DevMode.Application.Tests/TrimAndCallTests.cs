using DevMode.Application;
using DevMode.Domain;
using static DevMode.Application.Tests.Rig;

namespace DevMode.Application.Tests;

public sealed class MemoryTrimmerTests
{
    private static readonly Profile Dev = new() { Id = "dev", DisplayName = "Разработка", Allow = ["Code"] };

    [Fact]
    public void Trims_only_background_user_programs()
    {
        var processes = new[]
        {
            Proc(1, "Code", megabytes: 600),
            Proc(2, "Code", parent: 1, megabytes: 300),        // помощник VS Code — в белом списке через дерево
            Proc(3, "chrome", megabytes: 900, foreground: true),
            Proc(4, "chrome", parent: 3, megabytes: 400),      // дерево окна в фокусе
            Proc(5, "Spotify", megabytes: 250),
            Proc(6, "svchost", megabytes: 200, session: 0),
            Proc(7, "explorer", megabytes: 150),               // защищённый
            Proc(8, "tiny", megabytes: 10),                    // мелочь
            Proc(9, "Telegram", megabytes: 350),
        };

        var selected = MemoryTrimmer.Select(processes, Dev);

        Assert.Equal([9, 5], selected.Select(p => p.Pid)); // от больших к маленьким
    }

    [Fact]
    public void Trim_now_reports_trimmed_skipped_and_freed_memory()
    {
        var rig = new Rig();
        rig.Processes.Add(Proc(5, "Spotify", megabytes: 250), Now);
        rig.Processes.Add(Proc(9, "Telegram", megabytes: 350), Now);
        rig.Controller.Denied.Add(5);
        var trimmer = new MemoryTrimmer(rig.Processes, rig.Controller, rig.Metrics);
        var before = rig.Metrics.Available;

        var result = trimmer.TrimNow(Dev);

        Assert.Equal(1, result.Trimmed);
        Assert.Equal(1, result.Skipped);
        Assert.Equal(before, result.AvailableBytesBefore);
        Assert.Contains("trim 9", rig.Controller.Log);
        Assert.DoesNotContain(rig.Controller.Log, l => l.StartsWith("suspend", StringComparison.Ordinal)); // ничего не усыпляет
    }

    [Fact]
    public void Agent_trim_command_uses_the_profile_allow_list()
    {
        var rig = new Rig();
        rig.Processes.Add(Proc(1, "Code", megabytes: 600), Now);
        rig.Processes.Add(Proc(9, "Telegram", megabytes: 350), Now);
        var handler = new AgentRequestHandler(rig.CreateModes(), new InMemoryProfiles(Dev), rig.Metrics, new FixedTemperature(null),
            rig.Stats, new AutoModeDecider(rig.Clock), new AgentEvents(), rig.Clock, trimmer: new MemoryTrimmer(rig.Processes, rig.Controller, rig.Metrics));

        var response = handler.Handle(new AgentRequest("trim", "dev"));

        Assert.True(response.Ok);
        Assert.Contains("Сжато программ: 1", response.Message);
        Assert.Equal(["trim 9"], rig.Controller.Log);
    }
}

public sealed class CallProfileAutoModeTests
{
    private static readonly Profile Call = new() { Id = "call", DisplayName = "Созвон", AutoStartOn = ["Zoom"] };
    private static readonly Profile Dev = new() { Id = "dev", DisplayName = "Разработка", AutoStartOn = ["Code"] };
    private readonly FakeClock _clock = new(Now);

    [Fact]
    public void Call_stops_after_zoom_closes_even_if_vs_code_stays_open()
    {
        var auto = new AutoModeDecider(_clock);
        Assert.IsType<AutoModeAction.Start>(auto.Next([Proc(1, "Zoom"), Proc(2, "Code")], [Call, Dev], null));
        var session = new JournalSession { ProfileId = "call", AutoStarted = true, StartReason = SessionStartReason.AutoMode };

        auto.Next([Proc(2, "Code")], [Call, Dev], session); // Zoom закрыли
        _clock.Advance(AutoModeDecider.StopGrace);

        Assert.IsType<AutoModeAction.Stop>(auto.Next([Proc(2, "Code")], [Call, Dev], session));
        var next = Assert.IsType<AutoModeAction.Start>(auto.Next([Proc(2, "Code")], [Call, Dev], null));
        Assert.Equal("dev", next.Profile.Id); // после созвона — снова «Разработка»
    }

    [Fact]
    public void Manual_off_of_call_is_forgotten_once_zoom_closes()
    {
        var auto = new AutoModeDecider(_clock);
        auto.Next([Proc(1, "Zoom")], [Call, Dev], null);
        auto.SuppressUntilTriggerRestarts("call");

        Assert.IsType<AutoModeAction.Nothing>(auto.Next([Proc(1, "Zoom"), Proc(2, "Code")], [Call, Dev], null));
        auto.Next([Proc(2, "Code")], [Call, Dev], new JournalSession { ProfileId = "dev" }); // Zoom закрыт, VS Code открыт

        Assert.IsType<AutoModeAction.Start>(auto.Next([Proc(1, "Zoom"), Proc(2, "Code")], [Call, Dev], null));
    }

    [Fact]
    public void Shipped_call_profile_keeps_video_sound_and_editor()
    {
        var dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "profiles"));
        var call = new JsonProfileStore(dir).Find("call")!;

        Assert.Equal("Созвон", call.DisplayName);
        Assert.Contains("Zoom", call.Allow);
        Assert.Contains("ms-teams", call.Allow);
        Assert.Contains("chrome", call.Allow);   // Google Meet в браузере
        Assert.Contains("Code", call.Allow);     // live coding на собеседовании
        Assert.Equal(["Zoom"], call.AutoStartOn);
        Assert.Equal(100, call.Power?.MaxProcessorStatePercent);
    }
}
