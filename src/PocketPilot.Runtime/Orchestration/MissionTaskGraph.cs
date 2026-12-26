using PocketPilot.Contracts;

namespace PocketPilot.Runtime.Orchestration;

/// <summary>Validates mission task dependencies and selects tasks whose prerequisites are complete.</summary>
public static class MissionTaskGraph
{
    public static IReadOnlyList<MissionTaskDto> GetReadyTasks(IReadOnlyList<MissionTaskDto> tasks)
    {
        Validate(tasks);
        HashSet<string> completed = tasks.Where(task => task.Status.Equals("Completed", StringComparison.OrdinalIgnoreCase))
            .Select(task => task.Id).ToHashSet(StringComparer.Ordinal);
        return tasks.Where(task => task.Status.Equals("Pending", StringComparison.OrdinalIgnoreCase) &&
            task.DependsOn.All(completed.Contains)).ToArray();
    }

    public static void Validate(IReadOnlyList<MissionTaskDto> tasks)
    {
        Dictionary<string, MissionTaskDto> byId = new(StringComparer.Ordinal);
        foreach (MissionTaskDto task in tasks)
        {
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
