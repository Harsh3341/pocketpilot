using PocketPilot.Contracts;

namespace PocketPilot.Runtime.Orchestration;

/// <summary>Creates an editable local draft from an explicitly selected template.</summary>
public static class MissionPlanProposer
{
    public static MissionPlanProposal Propose(string goal, string template,
        IReadOnlyList<string> writeScope, IReadOnlyList<string> requiredChecks, MissionDto? existing = null)
    {
        if (string.IsNullOrWhiteSpace(goal)) throw new InvalidOperationException("A mission goal is required.");
        List<ProposedMissionTask> preserved = [];
        if (existing is not null)
        {
            HashSet<string> keep = existing.Tasks.Where(t => t.Status == "Completed" || t.Attempts.Count > 0).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            bool changed;
            do
            {
                int count = keep.Count;
                foreach (MissionTaskDto task in existing.Tasks.Where(t => keep.Contains(t.Id)))
                    foreach (string dependency in task.DependsOn) keep.Add(dependency);
                changed = count != keep.Count;
            } while (changed);
            preserved.AddRange(existing.Tasks.Where(t => keep.Contains(t.Id)).Select(t =>
                new ProposedMissionTask(t.Id, t.Name, t.Role, t.DependsOn, t.WriteScope, t.RequiredChecks, t.EstimatedMinutes ?? 15, [])));
        }
        string Unique(string id)
        {
            while (preserved.Any(t => t.Id == id)) id = "new-" + id;
            return id;
        }
        string implementId = Unique("implement");
        string exploreId = Unique("explore");
        string testId = Unique("test");
        string reviewId = Unique("review");
        ProposedMissionTask implement = new(implementId, goal.Trim(), "implementer",
            [], writeScope, requiredChecks, 30, []);
        if (template == "Solo") return new([.. preserved, implement]);
        if (template != "Team") throw new InvalidOperationException("Choose the Solo or Team template.");
        return new([
            .. preserved,
            new(exploreId, "Inspect the relevant code and report findings", "explorer", [], [], [], 15, []),
            implement with { DependsOn = [exploreId] },
            new(testId, "Verify the implementation", "tester", [implementId], [], requiredChecks, 20, []),
            new(reviewId, "Independently review the result", "reviewer", [testId], [], [], 15, [])
        ]);
    }
}
