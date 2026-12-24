using DevMode.Application;
using DevMode.Domain;

namespace DevMode.Application.Tests;

public sealed class ModeServiceTests
{
    private static readonly DateTimeOffset Started = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeProcesses _processes = new();
    private readonly FakeController _controller = new();
    private readonly FakePower _power = new();
    private readonly InMemoryJournal _journal = new();

    private static readonly Profile Dev = new()
    {
        Id = "dev",
        DisplayName = "Разработка",
        Allow = ["Code"],
        Suspend = ["Telegram"],
        DefaultAction = ProcessActionKind.Throttle,
        Power = new PowerSettings { MaxProcessorStatePercent = 99 },
    };

    private ModeService CreateService() =>
        new(_processes, _controller, _power, _journal, TimeProvider.System);

    [Fact]
    public void Apply_then_rollback_restores_everything_in_reverse_order()
    {
        _processes.Add(new ProcessSnapshot(1, 0, "Code", 500_000_000, 1), Started);
        _processes.Add(new ProcessSnapshot(2, 0, "Telegram", 300_000_000, 1), Started);
        _processes.Add(new ProcessSnapshot(3, 0, "Updater", 80_000_000, 1), Started);
        var service = CreateService();

        var result = service.Apply(Dev);
        Assert.Equal((1, 1), (result.Suspended, result.Throttled));
        Assert.Equal(_power.DevScheme, _power.Active);

        var restored = service.Rollback();

        Assert.Equal(3, restored);
        Assert.Equal(["suspend 2", "throttle 3", "unthrottle 3 BelowNormal", "resume 2"], _controller.Log);
        Assert.Equal(_power.Original, _power.Active);
        Assert.Null(_journal.Load());
    }

    [Fact]
    public void Rollback_skips_process_whose_pid_was_reused()
    {
        _processes.Add(new ProcessSnapshot(2, 0, "Telegram", 300_000_000, 1), Started);
        var service = CreateService();
        service.Apply(Dev);

        // Telegram закрылся, а его PID достался другому процессу.
        _processes.Replace(2, Started.AddMinutes(5));
        service.Rollback();

        Assert.DoesNotContain("resume 2", _controller.Log);
    }

    [Fact]
    public void Journal_is_written_before_the_change_so_a_crash_can_be_recovered()
    {
        _processes.Add(new ProcessSnapshot(2, 0, "Telegram", 300_000_000, 1), Started);
        _controller.OnSuspend = pid =>
            Assert.Contains(_journal.Load()!.Entries, e => e.Kind == ChangeKind.ProcessSuspended && e.Target == pid.ToString());

        CreateService().Apply(Dev);
    }

    [Fact]
    public void Second_apply_is_refused_while_mode_is_active()
    {
        var service = CreateService();
        service.Apply(Dev);

        Assert.Throws<InvalidOperationException>(() => service.Apply(Dev));
    }

    private sealed class FakeProcesses : IProcessSource
    {
        private readonly List<ProcessSnapshot> _list = [];
        private readonly Dictionary<int, DateTimeOffset> _start = [];

        public void Add(ProcessSnapshot p, DateTimeOffset start)
        {
            _list.Add(p);
            _start[p.Pid] = start;
        }

        public void Replace(int pid, DateTimeOffset newStart) => _start[pid] = newStart;

        public IReadOnlyList<ProcessSnapshot> GetProcesses() => _list;

        public DateTimeOffset? GetStartTime(int pid) => _start.TryGetValue(pid, out var t) ? t : null;
    }

    private sealed class FakeController : IProcessController
    {
        public List<string> Log { get; } = [];

        public Action<int>? OnSuspend { get; set; }

        public void Suspend(int pid)
        {
            OnSuspend?.Invoke(pid);
            Log.Add($"suspend {pid}");
        }

        public void Resume(int pid) => Log.Add($"resume {pid}");

        public string Throttle(int pid)
        {
            Log.Add($"throttle {pid}");
            return "BelowNormal";
        }

        public void Unthrottle(int pid, string originalPriority) => Log.Add($"unthrottle {pid} {originalPriority}");
    }

    private sealed class FakePower : IPowerManager
    {
        public Guid Original { get; } = Guid.NewGuid();

        public Guid DevScheme { get; } = Guid.NewGuid();

        public Guid Active { get; private set; }

        public FakePower() => Active = Original;

        public Guid GetActiveScheme() => Active;

        public void SetActiveScheme(Guid scheme) => Active = scheme;

        public Guid EnsureDevModeScheme(Guid baseScheme, int maxProcessorStatePercent) => DevScheme;
    }

    private sealed class InMemoryJournal : IJournalStore
    {
        private JournalSession? _session;

        public JournalSession? Load() => _session;

        public void Save(JournalSession session) => _session = session;

        public void Clear() => _session = null;
    }
}
