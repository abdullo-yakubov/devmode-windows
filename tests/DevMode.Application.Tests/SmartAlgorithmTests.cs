using DevMode.Application;
using DevMode.Domain;
using static DevMode.Application.Tests.Rig;

namespace DevMode.Application.Tests;

public sealed class SmartAlgorithmTests
{
    private readonly FakeClock _clock = new(Now);

    private static readonly Profile Smart = new()
    {
        Id = "dev",
        DisplayName = "Разработка",
        Allow = ["Code"],
        Smart = true,
        SuspendScore = 0.6,
        ThrottleScore = 0.25,
        MinimumMegabytesToSuspend = 50,
    };

    [Fact]
    public void Big_background_app_never_opened_gets_high_score()
    {
        var score = new ProcessScorer(_clock).Score(Proc(1, "Updater", megabytes: 600, cpu: 5), usage: null, "dev");

        // 0.5×1 + 0.2×0.5 + 0.3×1 = 0.9
        Assert.Equal(0.9, score.Total, 3);
        Assert.Equal(0, score.Habit);
    }

    [Fact]
    public void App_used_a_minute_ago_is_not_idle()
    {
        var usage = new AppUsage(Now.AddMinutes(-1), new Dictionary<string, int>());

        var score = new ProcessScorer(_clock).Score(Proc(1, "Telegram", megabytes: 300), usage, "dev");

        Assert.Equal(0, score.Idle);
    }

    [Fact]
    public void Habit_learned_in_this_profile_protects_the_app()
    {
        var usage = new AppUsage(Now.AddHours(-3), new Dictionary<string, int> { ["dev"] = 5, ["study"] = 0 });

        var inDev = new ProcessScorer(_clock).Score(Proc(1, "Telegram", megabytes: 800), usage, "dev");
        var inStudy = new ProcessScorer(_clock).Score(Proc(1, "Telegram", megabytes: 800), usage, "study");

        Assert.Equal(0, inDev.Total);      // в «Разработке» ты им пользуешься — не трогаем
        Assert.True(inStudy.Total >= 0.6); // в «Учёбе» — нет, можно усыпить
    }

    [Fact]
    public void Planner_uses_scores_for_apps_not_mentioned_in_profile()
    {
        var history = new InMemoryHistory();
        history.Set("Notes", new AppUsage(Now.AddMinutes(-1), new Dictionary<string, int>()));
        var planner = new ActionPlanner(new ProcessScorer(_clock), history);

        var plan = planner.Plan(
        [
            Proc(1, "Updater", megabytes: 600),      // большой, ни разу не открывали → усыпить
            Proc(2, "Helper", megabytes: 120),       // средний фоновый → ограничить
            Proc(3, "Notes", megabytes: 40),         // маленький, только что открывали → оставить
            Proc(4, "Code", megabytes: 900),         // белый список сильнее алгоритма
        ], Smart);

        Assert.Equal(ProcessActionKind.Suspend, plan[0].Kind);
        Assert.Equal(ProcessActionKind.Throttle, plan[1].Kind);
        Assert.Equal(ProcessActionKind.Keep, plan[2].Kind);
        Assert.Equal(DecisionReason.InProfileAllowList, plan[3].Reason);
        Assert.NotNull(plan[0].Score);
    }

    [Fact]
    public void Score_above_threshold_but_tiny_process_is_only_throttled()
    {
        var planner = new ActionPlanner(new ProcessScorer(_clock));
        var profile = new Profile { Id = "dev", DisplayName = "Р", Smart = true, SuspendScore = 0.3, MinimumMegabytesToSuspend = 50 };

        var action = Assert.Single(planner.Plan([Proc(1, "Tiny", megabytes: 20)], profile));

        Assert.Equal(ProcessActionKind.Throttle, action.Kind);
    }

    [Fact]
    public void Algorithm_cannot_touch_protected_processes()
    {
        var planner = new ActionPlanner(new ProcessScorer(_clock));

        var action = Assert.Single(planner.Plan([Proc(1, "explorer", megabytes: 900)], Smart));

        Assert.Equal(DecisionReason.ProtectedBySystemList, action.Reason);
    }
}
