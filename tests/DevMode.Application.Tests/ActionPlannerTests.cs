using DevMode.Application;
using DevMode.Domain;

namespace DevMode.Application.Tests;

public sealed class ActionPlannerTests
{
    private static readonly Profile Dev = new()
    {
        Id = "dev",
        DisplayName = "Разработка",
        Allow = ["Code", "rider64.exe"],
        Suspend = ["Telegram"],
        Throttle = ["chrome"],
        DefaultAction = ProcessActionKind.Suspend,
        MinimumMegabytesToSuspend = 50,
    };

    private readonly ActionPlanner _planner = new();

    [Theory]
    [InlineData("csrss")]
    [InlineData("explorer")]
    [InlineData("MsMpEng")]
    [InlineData("svchost")]
    public void Protected_processes_are_never_touched_even_if_profile_says_so(string name)
    {
        var profile = new Profile { Id = "bad", DisplayName = "Опасный", Suspend = [name] };

        var action = Single(_planner.Plan([Proc(10, name)], profile));

        Assert.Equal(ProcessActionKind.Keep, action.Kind);
        Assert.Equal(DecisionReason.ProtectedBySystemList, action.Reason);
    }

    [Fact]
    public void Services_in_session_zero_are_kept()
    {
        var action = Single(_planner.Plan([Proc(10, "SomeVendorService", session: 0)], Dev));

        Assert.Equal(DecisionReason.SystemSession, action.Reason);
    }

    [Fact]
    public void Allow_list_covers_the_whole_process_tree()
    {
        // VS Code -> node (Claude Code) -> node (MCP-сервер)
        var processes = new[]
        {
            Proc(100, "Code"),
            Proc(200, "node", parent: 100),
            Proc(300, "node", parent: 200, megabytes: 400),
        };

        var plan = _planner.Plan(processes, Dev);

        Assert.All(plan, a => Assert.Equal(ProcessActionKind.Keep, a.Kind));
        Assert.Equal(DecisionReason.ChildOfAllowedProcess, plan.Single(a => a.Process.Pid == 300).Reason);
    }

    [Fact]
    public void Exe_suffix_in_profile_is_ignored()
    {
        var action = Single(_planner.Plan([Proc(5, "rider64")], Dev));

        Assert.Equal(DecisionReason.InProfileAllowList, action.Reason);
    }

    [Fact]
    public void Foreground_window_is_never_suspended()
    {
        var action = Single(_planner.Plan([Proc(7, "Telegram", foreground: true)], Dev));

        Assert.Equal(ProcessActionKind.Keep, action.Kind);
        Assert.Equal(DecisionReason.ForegroundWindow, action.Reason);
    }

    [Fact]
    public void Explicit_rules_win_over_default_action()
    {
        var plan = _planner.Plan([Proc(1, "Telegram"), Proc(2, "chrome", megabytes: 900)], Dev);

        Assert.Equal(ProcessActionKind.Suspend, plan[0].Kind);
        Assert.Equal(ProcessActionKind.Throttle, plan[1].Kind);
    }

    [Fact]
    public void Small_background_processes_are_only_throttled()
    {
        var plan = _planner.Plan([Proc(1, "TinyHelper", megabytes: 10), Proc(2, "BigUpdater", megabytes: 300)], Dev);

        Assert.Equal((ProcessActionKind.Throttle, DecisionReason.BelowMemoryThreshold), (plan[0].Kind, plan[0].Reason));
        Assert.Equal((ProcessActionKind.Suspend, DecisionReason.DefaultForBackground), (plan[1].Kind, plan[1].Reason));
    }

    [Fact]
    public void Parent_pid_cycle_does_not_hang()
    {
        // Переиспользованные PID иногда дают «цикл» родителей.
        var processes = new[] { Proc(1, "Code", parent: 2), Proc(2, "node", parent: 1) };

        var plan = _planner.Plan(processes, Dev);

        Assert.Equal(2, plan.Count);
    }

    private static PlannedProcessAction Single(IReadOnlyList<PlannedProcessAction> plan) => Assert.Single(plan);

    private static ProcessSnapshot Proc(int pid, string name, int parent = 0, int megabytes = 100, int session = 1, bool foreground = false) =>
        new(pid, parent, name, megabytes * 1024L * 1024L, session, foreground);
}
