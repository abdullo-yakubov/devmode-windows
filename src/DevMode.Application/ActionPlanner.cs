using DevMode.Domain;

namespace DevMode.Application;

/// <summary>
/// Сердце DevMode: по списку процессов и профилю строит план действий.
/// Чистая функция без побочных эффектов — как `terraform plan`.
/// Ничего не меняет в системе, поэтому её легко тестировать.
/// </summary>
public sealed class ActionPlanner
{
    public IReadOnlyList<PlannedProcessAction> Plan(IReadOnlyList<ProcessSnapshot> processes, Profile profile)
    {
        ArgumentNullException.ThrowIfNull(processes);
        ArgumentNullException.ThrowIfNull(profile);

        var allow = ToSet(profile.Allow);
        var suspend = ToSet(profile.Suspend);
        var throttle = ToSet(profile.Throttle);
        var allowedTree = CollectAllowedTree(processes, allow);
        var foregroundTree = CollectTree(processes, processes.Where(p => p.HasForegroundWindow).Select(p => p.Pid));

        var plan = new List<PlannedProcessAction>(processes.Count);
        foreach (var process in processes)
        {
            plan.Add(Decide(process, profile, allow, suspend, throttle, allowedTree, foregroundTree));
        }

        return plan;
    }

    private static PlannedProcessAction Decide(
        ProcessSnapshot process,
        Profile profile,
        HashSet<string> allow,
        HashSet<string> suspend,
        HashSet<string> throttle,
        HashSet<int> allowedTree,
        HashSet<int> foregroundTree)
    {
        // Порядок проверок важен: сначала всё, что запрещает действие.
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

        if (allowedTree.Contains(process.Pid))
        {
            return Keep(process, DecisionReason.ChildOfAllowedProcess);
        }

        if (foregroundTree.Contains(process.Pid))
        {
            return Keep(process, DecisionReason.ForegroundWindow);
        }

        if (suspend.Contains(process.Name))
        {
            return new(process, ProcessActionKind.Suspend, DecisionReason.ExplicitProfileRule);
        }

        if (throttle.Contains(process.Name))
        {
            return new(process, ProcessActionKind.Throttle, DecisionReason.ExplicitProfileRule);
        }

        if (profile.DefaultAction == ProcessActionKind.Suspend &&
            process.PrivateMegabytes < profile.MinimumMegabytesToSuspend)
        {
            // Мелкий процесс: усыплять смысла нет, только ограничиваем.
            return new(process, ProcessActionKind.Throttle, DecisionReason.BelowMemoryThreshold);
        }

        return new(process, profile.DefaultAction, DecisionReason.DefaultForBackground);
    }

    /// <summary>
    /// Белый список действует на всё дерево: VS Code запускает десятки помощников,
    /// а Claude Code и Codex работают через node.exe, который мы не знаем по имени.
    /// </summary>
    private static HashSet<int> CollectAllowedTree(IReadOnlyList<ProcessSnapshot> processes, HashSet<string> allow) =>
        CollectTree(processes, processes.Where(p => allow.Contains(p.Name)).Select(p => p.Pid));

    private static HashSet<int> CollectTree(IReadOnlyList<ProcessSnapshot> processes, IEnumerable<int> roots)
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

    private static HashSet<string> ToSet(IEnumerable<string> names) =>
        new(names.Select(StripExe), StringComparer.OrdinalIgnoreCase);

    private static string StripExe(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
}
