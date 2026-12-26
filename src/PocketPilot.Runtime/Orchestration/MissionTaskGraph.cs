using PocketPilot.Contracts;

namespace PocketPilot.Runtime.Orchestration;

public sealed record MissionTaskScopeConflict(string FirstTaskId, string SecondTaskId, IReadOnlyList<string> OverlappingPaths);

/// <summary>Validates mission task dependencies and selects tasks whose prerequisites are complete.</summary>
public static class MissionTaskGraph
{
    public static MissionTaskDto[] InDependencyOrder(IReadOnlyList<MissionTaskDto> tasks, string? target = null)
    {
        Validate(tasks);
        var byId = tasks.ToDictionary(task => task.Id, StringComparer.Ordinal);
        List<MissionTaskDto> ordered = [];
        HashSet<string> visited = new(StringComparer.Ordinal);
        if (target is null)
            foreach (var task in tasks) Visit(task.Id);
        else Visit(target);
        return ordered.ToArray();

        void Visit(string id)
        {
            if (!visited.Add(id)) return;
            foreach (string dependency in byId[id].DependsOn) Visit(dependency);
            if (id != target) ordered.Add(byId[id]);
        }
    }

    public static IReadOnlyList<MissionTaskDto> GetDependencyOrder(IReadOnlyList<MissionTaskDto> tasks, string taskId)
        => InDependencyOrder(tasks, taskId);

    public static bool AreWriteScopesDisjoint(MissionTaskDto first, MissionTaskDto second)
    {
        if (first.WriteScope.Count == 0 || second.WriteScope.Count == 0) return false;
        string[] firstPaths = first.WriteScope.Select(NormalizeRelativeScope).ToArray();
        string[] secondPaths = second.WriteScope.Select(NormalizeRelativeScope).ToArray();
        return firstPaths.All(left => left.Length > 0 &&
            secondPaths.All(right => right.Length > 0 && !PathsOverlap(left, right)));
    }

    public static bool InScope(IReadOnlyList<string> scopes, string path)
        => scopes.Count == 0 || scopes.Select(NormalizeRelativeScope).Any(scope =>
            scope.Length == 0 || IsSameOrParent(scope, path));

    public static bool HasDependencyPath(IReadOnlyList<MissionTaskDto> tasks, string taskId, string ancestorId)
        => GetDependencyOrder(tasks, taskId).Any(task => task.Id == ancestorId);

    public static IReadOnlyList<MissionTaskDto> GetReadyTasks(IReadOnlyList<MissionTaskDto> tasks)
    {
        Validate(tasks);
        HashSet<string> completed = tasks.Where(task => task.Status.Equals("Completed", StringComparison.OrdinalIgnoreCase))
            .Select(task => task.Id).ToHashSet(StringComparer.Ordinal);
        return tasks.Where(task => task.Status.Equals("Pending", StringComparison.OrdinalIgnoreCase) &&
            task.DependsOn.All(completed.Contains)).ToArray();
    }

    /// <summary>Finds normalized write-scope overlaps between tasks with no dependency path between them.</summary>
    public static IReadOnlyList<MissionTaskScopeConflict> FindWriteScopeOverlaps(IReadOnlyList<MissionTaskDto> tasks)
    {
        Validate(tasks);
        Dictionary<string, MissionTaskDto> byId = tasks.ToDictionary(task => task.Id, StringComparer.Ordinal);
        Dictionary<string, HashSet<string>> dependencies = new(StringComparer.Ordinal);
        foreach (MissionTaskDto task in tasks)
        {
            HashSet<string> reachable = new(StringComparer.Ordinal);
            AddDependencies(task.Id);
            dependencies[task.Id] = reachable;

            void AddDependencies(string id)
            {
                foreach (string dependency in byId[id].DependsOn)
                    if (reachable.Add(dependency)) AddDependencies(dependency);
            }
        }

        Dictionary<string, string[]> normalizedScopes = tasks.ToDictionary(
            task => task.Id,
            task => task.WriteScope.Select(NormalizeRelativeScope).Where(path => path.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ThenBy(path => path, StringComparer.Ordinal).ToArray(),
            StringComparer.Ordinal);

        List<MissionTaskScopeConflict> conflicts = [];
        MissionTaskDto[] orderedTasks = tasks.OrderBy(task => task.Id, StringComparer.Ordinal).ToArray();
        for (int firstIndex = 0; firstIndex < orderedTasks.Length; firstIndex++)
        {
            MissionTaskDto first = orderedTasks[firstIndex];
            for (int secondIndex = firstIndex + 1; secondIndex < orderedTasks.Length; secondIndex++)
            {
                MissionTaskDto second = orderedTasks[secondIndex];
                if (dependencies[first.Id].Contains(second.Id) || dependencies[second.Id].Contains(first.Id)) continue;

                List<string> overlaps = [];
                foreach (string firstPath in normalizedScopes[first.Id])
                    foreach (string secondPath in normalizedScopes[second.Id])
                        if (PathsOverlap(firstPath, secondPath))
                            overlaps.Add(MoreSpecificPath(firstPath, secondPath));

                string[] distinctOverlaps = overlaps.Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ThenBy(path => path, StringComparer.Ordinal).ToArray();
                if (distinctOverlaps.Length > 0) conflicts.Add(new(first.Id, second.Id, distinctOverlaps));
            }
        }
        return conflicts;
    }

    private static bool PathsOverlap(string first, string second)
        => IsSameOrParent(first, second) || IsSameOrParent(second, first);

    private static bool IsSameOrParent(string parent, string path)
        => path.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
           path.StartsWith(parent + "/", StringComparison.OrdinalIgnoreCase);

    private static string MoreSpecificPath(string first, string second)
        => first.Length >= second.Length ? first : second;

    private static string NormalizeRelativeScope(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        string normalized = path.Trim().Replace('\\', '/');
        if (normalized.StartsWith("/", StringComparison.Ordinal) ||
            (normalized.Length >= 2 && char.IsLetter(normalized[0]) && normalized[1] == ':'))
            throw new InvalidOperationException($"Mission write scope '{path}' must be relative to the workspace.");

        List<string> segments = [];
        foreach (string segment in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".") continue;
            if (segment == "..")
            {
                if (segments.Count == 0)
                    throw new InvalidOperationException($"Mission write scope '{path}' cannot escape the workspace.");
                segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(segment);
        }
        return string.Join('/', segments);
    }

    public static void Validate(IReadOnlyList<MissionTaskDto> tasks)
    {
        Dictionary<string, MissionTaskDto> byId = new(StringComparer.Ordinal);
        foreach (MissionTaskDto task in tasks)
        {
            foreach (string scope in task.WriteScope) NormalizeRelativeScope(scope);
            if (string.IsNullOrWhiteSpace(task.Id)) throw new InvalidOperationException("Every mission task needs an ID.");
            if (!byId.TryAdd(task.Id, task)) throw new InvalidOperationException($"Duplicate mission task ID '{task.Id}'.");
        }

        foreach (MissionTaskDto task in tasks)
            foreach (string dependency in task.DependsOn)
                if (!byId.ContainsKey(dependency)) throw new InvalidOperationException($"Task '{task.Id}' depends on missing task '{dependency}'.");

        Dictionary<string, byte> state = new(StringComparer.Ordinal);
        foreach (string id in byId.Keys) Visit(id);

        void Visit(string id)
        {
            if (state.TryGetValue(id, out byte mark))
            {
                if (mark == 1) throw new InvalidOperationException("Mission task dependencies contain a cycle.");
                if (mark == 2) return;
            }
            state[id] = 1;
            foreach (string dependency in byId[id].DependsOn) Visit(dependency);
            state[id] = 2;
        }
    }
}
