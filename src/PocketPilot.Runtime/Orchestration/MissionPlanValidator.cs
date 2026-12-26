using PocketPilot.Contracts;

namespace PocketPilot.Runtime.Orchestration;

/// <summary>Validates a draft without dispatching providers or modifying mission state.</summary>
public static class MissionPlanValidator
{
    public static MissionPlanValidation Validate(
        MissionPlanProposal proposal,
        MissionDto? existing = null,
        IReadOnlyCollection<string>? approvedPermissions = null)
    {
        List<string> errors = [];
        List<string> approvals = [];
        List<string> order = [];
        if (proposal.Tasks.Count == 0) errors.Add("The plan must contain at least one task.");
        if (proposal.Tasks.Count > 100) errors.Add("The plan cannot contain more than 100 tasks.");
        if (errors.Count > 0) return new(false, errors, approvals, order);

        Dictionary<string, ProposedMissionTask> tasks = new(StringComparer.Ordinal);
        Dictionary<string, string[]> scopes = new(StringComparer.Ordinal);
        foreach (ProposedMissionTask task in proposal.Tasks)
        {
            if (string.IsNullOrWhiteSpace(task.Id) || !tasks.TryAdd(task.Id, task))
            {
                errors.Add($"Missing or duplicate task ID '{task.Id}'.");
                continue;
            }
            if (string.IsNullOrWhiteSpace(task.Name) || string.IsNullOrWhiteSpace(task.Role))
                errors.Add($"Task '{task.Id}' needs a name and role.");
            if (task.EstimatedMinutes <= 0)
                errors.Add($"Task '{task.Id}' needs a positive effort estimate.");
            if (task.RequiredChecks.Any(string.IsNullOrWhiteSpace) || task.Permissions.Any(string.IsNullOrWhiteSpace))
                errors.Add($"Task '{task.Id}' contains an empty check or permission.");
            List<string> normalized = [];
            foreach (string path in task.WriteScope)
            {
                string? scope = Normalize(path);
                if (scope is null) errors.Add($"Task '{task.Id}' has an invalid workspace-relative scope '{path}'.");
                else normalized.Add(scope);
            }
            scopes[task.Id] = normalized.ToArray();
        }

        foreach (ProposedMissionTask task in tasks.Values)
            foreach (string dependency in task.DependsOn)
                if (!tasks.ContainsKey(dependency)) errors.Add($"Task '{task.Id}' depends on missing task '{dependency}'.");

        Dictionary<string, byte> state = new(StringComparer.Ordinal);
        bool Visit(string id)
        {
            if (state.TryGetValue(id, out byte mark)) return mark == 2;
            state[id] = 1;
            foreach (string dependency in tasks[id].DependsOn)
                if (tasks.ContainsKey(dependency) && !Visit(dependency)) return false;
            state[id] = 2;
            order.Add(id);
            return true;
        }
        foreach (string id in tasks.Keys.Order(StringComparer.Ordinal))
            if (!Visit(id))
            {
                errors.Add("Mission task dependencies contain a cycle.");
                order.Clear();
                break;
            }

        Dictionary<string, MissionTaskDto> previous = (existing?.Tasks ?? []).ToDictionary(t => t.Id, StringComparer.Ordinal);
        string[] priorScopes = previous.Values.SelectMany(t => t.WriteScope).Select(Normalize)
            .Where(path => path is not null).Select(path => path!).ToArray();
        foreach (MissionTaskDto completed in previous.Values.Where(t => t.Status == "Completed"))
        {
            if (!tasks.TryGetValue(completed.Id, out ProposedMissionTask? draft) ||
                completed.Name != draft.Name || completed.Role != draft.Role ||
                !completed.DependsOn.SequenceEqual(draft.DependsOn) ||
                !completed.WriteScope.SequenceEqual(draft.WriteScope) ||
                !completed.RequiredChecks.SequenceEqual(draft.RequiredChecks))
                errors.Add($"Completed task '{completed.Id}' must be preserved.");
        }
        HashSet<string> permissions = new(approvedPermissions ?? [], StringComparer.Ordinal);
        foreach (ProposedMissionTask task in tasks.Values)
        {
            string[] permittedScopes = previous.TryGetValue(task.Id, out MissionTaskDto? old)
                ? old.WriteScope.Select(Normalize).Where(p => p is not null).Select(p => p!).ToArray()
                : priorScopes;
            if (existing is not null)
            {
                if (task.WriteScope.Count == 0 && !IsReadOnlyRole(task.Role) &&
                    (!previous.TryGetValue(task.Id, out MissionTaskDto? prior) || prior.WriteScope.Count > 0 || prior.Role != task.Role))
                    approvals.Add($"Task '{task.Id}' has no explicit write scope and may write anywhere in the workspace.");
                foreach (string scope in scopes[task.Id])
                    if (!permittedScopes.Any(parent => scope.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
                        scope.StartsWith(parent + "/", StringComparison.OrdinalIgnoreCase)))
                        approvals.Add($"Task '{task.Id}' expands write scope to '{scope}'.");
            }
            foreach (string permission in task.Permissions.Distinct(StringComparer.Ordinal))
                if (!permissions.Contains(permission)) approvals.Add($"Task '{task.Id}' requests permission '{permission}'.");
        }
        return new(errors.Count == 0, errors, approvals.Distinct(StringComparer.Ordinal).ToArray(),
            errors.Count == 0 ? order : []);
    }

    private static bool IsReadOnlyRole(string role) =>
        role.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
        role.Equals("architect", StringComparison.OrdinalIgnoreCase) ||
        role.Equals("reviewer", StringComparison.OrdinalIgnoreCase);

    private static string? Normalize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string value = path.Trim().Replace('\\', '/');
        if (value.StartsWith('/') || (value.Length >= 2 && value[1] == ':') ||
            value.IndexOfAny(['*', '?', '\0']) >= 0) return null;
        List<string> parts = [];
        foreach (string part in value.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (parts.Count == 0) return null;
                parts.RemoveAt(parts.Count - 1);
            }
            else parts.Add(part);
        }
        return parts.Count == 0 ? null : string.Join('/', parts);
    }
}
