using DevMode.Domain;

namespace DevMode.Application;

/// <summary>
/// Сердце DevMode: по списку процессов и профилю строит план действий.
/// Ничего не меняет в системе — как `terraform plan`, поэтому её легко тестировать.
///
/// Решение принимается в два этапа:
///   1. Жёсткие правила (нельзя трогать): системные процессы, службы, белый список
///      и всё его дерево, окно в фокусе. Их не может отменить ни профиль, ни алгоритм.
///   2. Мягкие правила: явные списки профиля, затем умный алгоритм
///      (<see cref="ProcessScorer"/>) или действие по умолчанию.
/// </summary>
public sealed class ActionPlanner(ProcessScorer? scorer = null, IUsageHistory? history = null)
{
    public IReadOnlyList<PlannedProcessAction> Plan(IReadOnlyList<ProcessSnapshot> processes, Profile profile)
    {
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentNullException.ThrowIfNull(profile);

        var allow = ToSet(profile.Allow);
        var suspend = ToSet(profile.Suspend);
        var throttle = ToSet(profile.Throttle);
        var allowedTree = CollectTree(processes, processes.Where(p => allow.Contains(p.Name)).Select(p => p.Pid));
        var foregroundTree = CollectTree(processes, processes.Where(p => p.HasForegroundWindow).Select(p => p.Pid));

        var plan = new List<PlannedProcessAction>(processes.Count);
        foreach (var process in processes)
        {
            plan.Add(HardRule(process, allow, allowedTree, foregroundTree)
                     ?? SoftRule(process, profile, suspend, throttle));
        }

        return plan;
    }

    private static PlannedProcessAction? HardRule(
        ProcessSnapshot process, HashSet<string> allow, HashSet<int> allowedTree, HashSet<int> foregroundTree)
    {
        if (ProtectedProcesses.Contains(process.Name))
        {
            return Keep(process, DecisionReason.ProtectedBySystemList);
        }

        if (process.SessionId == 0)
        {
            return Keep(process, DecisionReason.SystemSession);
        }

        if (allow.Contains(process.Name))
        {
            return Keep(process, DecisionReason.InProfileAllowList);
        }

        // Белый список действует на всё дерево: VS Code запускает десятки помощников,
        // а Claude Code и Codex работают через node.exe.
        if (allowedTree.Contains(process.Pid))
        {
            return Keep(process, DecisionReason.ChildOfAllowedProcess);
        }

        return foregroundTree.Contains(process.Pid) ? Keep(process, DecisionReason.ForegroundWindow) : null;
    }

    private PlannedProcessAction SoftRule(
        ProcessSnapshot process, Profile profile, HashSet<string> suspend, HashSet<string> throttle)
    {
        if (suspend.Contains(process.Name))
        {
            return new(process, ProcessActionKind.Suspend, DecisionReason.ExplicitProfileRule);
        }

        if (throttle.Contains(process.Name))
        {
            return new(process, ProcessActionKind.Throttle, DecisionReason.ExplicitProfileRule);
        }

        if (profile.Smart && scorer is not null)
        {
            var score = scorer.Score(process, history?.Get(process.Name), profile.Id);
            var kind = score.Total >= profile.SuspendScore && process.PrivateMegabytes >= profile.MinimumMegabytesToSuspend
                ? ProcessActionKind.Suspend
                : score.Total >= profile.ThrottleScore ? ProcessActionKind.Throttle : ProcessActionKind.Keep;
            return new(process, kind, DecisionReason.SmartScore, score);
        }

        if (profile.DefaultAction == ProcessActionKind.Suspend &&
            process.PrivateMegabytes < profile.MinimumMegabytesToSuspend)
        {
            // Мелкий процесс: усыплять смысла нет, только ограничиваем.
            return new(process, ProcessActionKind.Throttle, DecisionReason.BelowMemoryThreshold);
        }

        return new(process, profile.DefaultAction, DecisionReason.DefaultForBackground);
    }

    internal static HashSet<int> CollectTree(IReadOnlyList<ProcessSnapshot> processes, IEnumerable<int> roots)
    {
        var children = processes
            .Where(p => p.ParentPid != 0 && p.ParentPid != p.Pid)
            .ToLookup(p => p.ParentPid, p => p.Pid);

        var result = new HashSet<int>();
        var queue = new Queue<int>(roots);
        while (queue.Count > 0)
        {
            var pid = queue.Dequeue();
            if (!result.Add(pid))
            {
                continue; // защита от циклов при переиспользованных PID
            }

            foreach (var child in children[pid])
            {
                queue.Enqueue(child);
            }
        }

        return result;
    }

    private static PlannedProcessAction Keep(ProcessSnapshot process, DecisionReason reason) =>
        new(process, ProcessActionKind.Keep, reason);

    internal static HashSet<string> ToSet(IEnumerable<string> names) =>
        new(names.Select(StripExe), StringComparer.OrdinalIgnoreCase);

    internal static string StripExe(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
}
