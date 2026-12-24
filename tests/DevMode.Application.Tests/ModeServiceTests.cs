using DevMode.Application;
using DevMode.Domain;
using static DevMode.Application.Tests.Rig;

namespace DevMode.Application.Tests;

public sealed class ModeServiceTests
{
    private readonly Rig _rig = new();

    private static readonly Profile Dev = new()
    {
        Id = "dev",
        DisplayName = "Разработка",
        Allow = ["Code"],
        Suspend = ["Telegram"],
        DefaultAction = ProcessActionKind.Throttle,
        Power = new PowerSettings { MaxProcessorStatePercent = 99 },
    };

    [Fact]
    public void Apply_then_rollback_restores_everything_in_reverse_order()
    {
        _rig.Processes.Add(Proc(1, "Code", megabytes: 500), Now);
        _rig.Processes.Add(Proc(2, "Telegram", megabytes: 300), Now);
        _rig.Processes.Add(Proc(3, "Updater", megabytes: 80), Now);
        var modes = _rig.CreateModes();

        var result = modes.Apply(Dev);
        Assert.Equal((1, 1), (result.Suspended, result.Throttled));
        Assert.Equal(_rig.Power.DevScheme, _rig.Power.Active);

        var restored = modes.Rollback();

        Assert.Equal(3, restored);
        Assert.Equal(["suspend 2", "throttle 3", "unthrottle 3 BelowNormal", "resume 2"], _rig.Controller.Log);
        Assert.Equal(_rig.Power.Original, _rig.Power.Active);
        Assert.Null(_rig.Journal.Load());
    }

    [Fact]
    public void Rollback_skips_process_whose_pid_was_reused()
    {
        _rig.Processes.Add(Proc(2, "Telegram", megabytes: 300), Now);
        var modes = _rig.CreateModes();
        modes.Apply(Dev);

        // Telegram закрылся, а его PID достался другому процессу.
        _rig.Processes.Replace(2, Now.AddMinutes(5));
        modes.Rollback();

        Assert.DoesNotContain("resume 2", _rig.Controller.Log);
    }

    [Fact]
    public void Journal_is_written_before_the_change_so_a_crash_can_be_recovered()
    {
        _rig.Processes.Add(Proc(2, "Telegram", megabytes: 300), Now);
        _rig.Controller.OnSuspend = pid =>
            Assert.Contains(_rig.Journal.Load()!.Entries, e => e.Kind == ChangeKind.ProcessSuspended && e.Target == pid.ToString());

        _rig.CreateModes().Apply(Dev);
    }

    [Fact]
    public void Second_apply_is_refused_while_mode_is_active()
    {
        var modes = _rig.CreateModes();
        modes.Apply(Dev);

        Assert.Throws<InvalidOperationException>(() => modes.Apply(Dev));
    }

    [Fact]
    public void Services_are_stopped_and_restarted_but_protected_ones_are_skipped()
    {
        _rig.Services.States["SysMain"] = ServiceRunState.Running;
        _rig.Services.States["WinDefend"] = ServiceRunState.Running;
        var profile = new Profile { Id = "s", DisplayName = "С", StopServices = ["SysMain", "WinDefend", "Missing"] };
        var modes = _rig.CreateModes();

        var result = modes.Apply(profile);
        modes.Rollback();

        Assert.Equal(1, result.ServicesStopped);
        Assert.Equal(["stop SysMain", "start SysMain"], _rig.Services.Log);
        Assert.Contains(result.Errors, e => e.Contains("WinDefend", StringComparison.Ordinal));
    }

    [Fact]
    public void Services_are_skipped_without_admin_rights()
    {
        _rig.Services.IsElevated = false;
        _rig.Services.States["SysMain"] = ServiceRunState.Running;
        var profile = new Profile { Id = "s", DisplayName = "С", StopServices = ["SysMain"] };

        var result = _rig.CreateModes().Apply(profile);

        Assert.Empty(_rig.Services.Log);
        Assert.Contains(result.Errors, e => e.Contains("администратора", StringComparison.Ordinal));
    }

    [Fact]
    public void Rollback_records_session_statistics_for_the_daily_report()
    {
        var modes = _rig.CreateModes();
        _rig.Metrics.Available = 1L << 30;
        _rig.Processes.Add(Proc(2, "Telegram", megabytes: 300), Now);
        modes.Apply(Dev, autoStarted: true);
        _rig.Clock.Advance(TimeSpan.FromHours(1));

        modes.Rollback();

        var stat = Assert.Single(_rig.Stats.Items);
        Assert.Equal("dev", stat.ProfileId);
        Assert.Equal(TimeSpan.FromHours(1), stat.Duration);
        Assert.True(stat.AutoStarted);
        Assert.Equal(1, stat.SuspendedCount);
    }

    [Fact]
    public void Rollback_keeps_failed_restorations_for_a_later_retry()
    {
        _rig.Services.States["SysMain"] = ServiceRunState.Running;
        var profile = new Profile { Id = "s", DisplayName = "С", StopServices = ["SysMain"] };
        var modes = _rig.CreateModes();
        modes.Apply(profile);
        _rig.Services.OnStart = _ => throw new InvalidOperationException("temporary failure");

        Assert.Equal(0, modes.Rollback());
        Assert.Contains(_rig.Journal.Load()!.Entries, entry => entry.Kind == ChangeKind.ServiceStopped);
        Assert.Empty(_rig.Stats.Items);

        _rig.Services.OnStart = null;
        Assert.Equal(1, modes.Rollback());
        Assert.Null(_rig.Journal.Load());
        Assert.Single(_rig.Stats.Items);
    }

    [Fact]
    public void Rollback_removes_entries_already_restored_before_a_later_failure()
    {
        _rig.Services.States["SysMain"] = ServiceRunState.Running;
        _rig.Processes.Add(Proc(2, "Telegram", megabytes: 300), Now);
        var profile = new Profile
        {
            Id = "s",
            DisplayName = "С",
            Suspend = ["Telegram"],
            StopServices = ["SysMain"],
        };
        var modes = _rig.CreateModes();
        modes.Apply(profile);
        _rig.Services.OnStart = _ => throw new InvalidOperationException("temporary failure");

        Assert.Equal(1, modes.Rollback());
        Assert.DoesNotContain(_rig.Journal.Load()!.Entries, entry => entry.Kind == ChangeKind.ProcessSuspended);
        Assert.Contains(_rig.Journal.Load()!.Entries, entry => entry.Kind == ChangeKind.ServiceStopped);
        Assert.Empty(_rig.Stats.Items);
    }

    [Fact]
    public void Throttle_failure_keeps_the_original_priority_for_rollback()
    {
        _rig.Processes.Add(Proc(3, "Updater", megabytes: 100), Now);
        _rig.Controller.OnThrottle = _ => throw new InvalidOperationException("partial update");
        var profile = new Profile { Id = "s", DisplayName = "С", DefaultAction = ProcessActionKind.Throttle };
        var modes = _rig.CreateModes();

        var result = modes.Apply(profile);

        Assert.Equal(1, result.Failed);
        Assert.Equal("BelowNormal", Assert.Single(_rig.Journal.Load()!.Entries).OriginalValue);
        Assert.Equal(1, modes.Rollback());
        Assert.Contains("unthrottle 3 BelowNormal", _rig.Controller.Log);
    }
}
