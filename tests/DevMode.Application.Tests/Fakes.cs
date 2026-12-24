using DevMode.Application;
using DevMode.Domain;

namespace DevMode.Application.Tests;

/// <summary>Управляемые часы для тестов: время идёт, только когда мы скажем.</summary>
internal sealed class FakeClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

internal sealed class FakeProcesses : IProcessSource
{
    private readonly List<ProcessSnapshot> _list = [];
    private readonly Dictionary<int, DateTimeOffset> _start = [];

    public void Add(ProcessSnapshot p, DateTimeOffset start)
    {
        _list.Add(p);
        _start[p.Pid] = start;
    }

    public void Replace(int pid, DateTimeOffset newStart) => _start[pid] = newStart;

    public void Clear()
    {
        _list.Clear();
        _start.Clear();
    }

    public IReadOnlyList<ProcessSnapshot> GetProcesses(bool measureCpu = false) => _list.ToList();

    public DateTimeOffset? GetStartTime(int pid) => _start.TryGetValue(pid, out var t) ? t : null;
}

internal sealed class FakeController : IProcessController
{
    public List<string> Log { get; } = [];

    public Action<int>? OnSuspend { get; set; }

    public Action<int>? OnThrottle { get; set; }

    public void Suspend(int pid)
    {
        OnSuspend?.Invoke(pid);
        Log.Add($"suspend {pid}");
    }

    public void Resume(int pid) => Log.Add($"resume {pid}");

    public string GetPriority(int pid) => "BelowNormal";

    public void Throttle(int pid)
    {
        Log.Add($"throttle {pid}");
        OnThrottle?.Invoke(pid);
    }

    public void Unthrottle(int pid, string originalPriority) => Log.Add($"unthrottle {pid} {originalPriority}");
}

internal sealed class FakePower : IPowerManager
{
    public FakePower() => Active = Original;

    public Guid Original { get; } = Guid.NewGuid();

    public Guid DevScheme { get; } = Guid.NewGuid();

    public Guid Active { get; private set; }

    public Guid GetActiveScheme() => Active;

    public void SetActiveScheme(Guid scheme) => Active = scheme;

    public Guid EnsureDevModeScheme(Guid baseScheme, int maxProcessorStatePercent) => DevScheme;
}

internal sealed class FakeServices : IServiceManager
{
    public bool IsElevated { get; set; } = true;

    public Dictionary<string, ServiceRunState> States { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Log { get; } = [];

    public Action<string>? OnStart { get; set; }

    public ServiceRunState GetState(string serviceName) => States.GetValueOrDefault(serviceName, ServiceRunState.NotFound);

    public void Stop(string serviceName, TimeSpan timeout)
    {
        Log.Add($"stop {serviceName}");
        States[serviceName] = ServiceRunState.Stopped;
    }

    public void Start(string serviceName, TimeSpan timeout)
    {
        Log.Add($"start {serviceName}");
        States[serviceName] = ServiceRunState.Running;
        OnStart?.Invoke(serviceName);
    }
}

internal sealed class FakeMetrics : ISystemMetrics
{
    public long Total { get; set; } = 8L * 1024 * 1024 * 1024;

    public long Available { get; set; } = 1L * 1024 * 1024 * 1024;

    public MemoryStatus GetMemoryStatus() => new(Total, Available);

    public MetricsSample Sample() => new(Available, Total, Total / 2, 10, 200);
}

internal sealed class InMemoryJournal : IJournalStore
{
    private JournalSession? _session;

    public JournalSession? Load() => _session;

    public void Save(JournalSession session) => _session = session;

    public void Clear() => _session = null;
}

internal sealed class InMemoryStats : IStatsStore
{
    public List<SessionStat> Items { get; } = [];

    public void Append(SessionStat stat)
    {
        if (stat.SessionId == Guid.Empty || Items.All(existing => existing.SessionId != stat.SessionId))
        {
            Items.Add(stat);
        }
    }

    public IReadOnlyList<SessionStat> Load() => Items;
}

internal sealed class InMemoryHistory : IUsageHistory
{
    private readonly Dictionary<string, AppUsage> _data = new(StringComparer.OrdinalIgnoreCase);

    public void Set(string name, AppUsage usage) => _data[name] = usage;

    public AppUsage? Get(string processName) => _data.GetValueOrDefault(processName);

    public void RecordForeground(string processName, string? activeProfileId, DateTimeOffset at) =>
        _data[processName] = new AppUsage(at, new Dictionary<string, int>());
}

internal sealed class InMemoryProfiles(params Profile[] profiles) : IProfileStore
{
    public IReadOnlyList<Profile> GetAll() => profiles;

    public Profile? Find(string id) => profiles.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
}

internal sealed class FixedTemperature(double? celsius) : ITemperatureSensor
{
    public double? ReadCelsius() => celsius;
}

/// <summary>Собирает ModeService на фейках.</summary>
internal sealed class Rig
{
    public static readonly DateTimeOffset Now = new(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);

    public FakeClock Clock { get; } = new(Now);

    public FakeProcesses Processes { get; } = new();

    public FakeController Controller { get; } = new();

    public FakePower Power { get; } = new();

    public FakeServices Services { get; } = new();

    public FakeMetrics Metrics { get; } = new();

    public InMemoryJournal Journal { get; } = new();

    public InMemoryStats Stats { get; } = new();

    public InMemoryHistory History { get; } = new();

    public ModeService CreateModes() =>
        new(new ModeDependencies(Processes, Controller, Power, Services, Metrics, Journal, Stats, History, Clock))
        {
            Settle = TimeSpan.Zero,
        };

    public static ProcessSnapshot Proc(int pid, string name, int parent = 0, int megabytes = 100, int session = 1, bool foreground = false, double cpu = 0) =>
        new(pid, parent, name, megabytes * 1024L * 1024L, session, foreground, cpu);
}
