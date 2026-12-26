using System.Security.Cryptography;
using System.Text.Json;
using PocketPilot.Contracts;

namespace PocketPilot.Runtime.Orchestration;

public sealed record MissionExecutionDecision(string Strategy, int WorkerLimit, string Reason);

/// <summary>Determines execution permissions from the persisted plan without invoking providers.</summary>
public static class MissionExecutionPolicy
{
    public static string NormalizeMode(string? input)
    {
        string value = string.IsNullOrWhiteSpace(input) ? "Auto" : input.Trim();
        return new[] { "Auto", "Manual", "Debate", "Autopilot" }
            .FirstOrDefault(mode => mode.Equals(value, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Mission mode must be Auto, Manual, Debate or Autopilot.");
    }

    public static string Fingerprint(MissionDto mission)
    {
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(new
        {
            mission.Id, mission.Goal, mission.WorkspacePath, mission.MaxConcurrency,
            mission.MaxDispatchTurns, mission.MaxElapsedSeconds,
            Tasks = mission.Tasks.Select(task => new
            {
                task.Id, task.Name, task.Role, task.DependsOn, task.WriteScope, task.RequiredChecks
            }).ToArray()
        });
        return Convert.ToHexString(SHA256.HashData(data));
    }

    public static bool IsApproved(MissionDto mission)
        => mission.Events.LastOrDefault(item => item.Kind == "PlanApproved")?.Message == Fingerprint(mission);

    public static MissionExecutionDecision Decide(MissionDto mission)
    {
        if (mission.Mode == "Debate") return new("Debate", 1, "Two independently requested read-only proposals are permitted.");
        if (mission.Mode == "Manual") return new("Manual", 1, "Each task requires an explicit start.");
        if (mission.Mode == "Autopilot" && !IsApproved(mission))
            return new("AwaitingApproval", 0, "Approve the current plan before running tasks or checks.");
        bool parallel = mission.MaxConcurrency > 1 && mission.Tasks.Any(first => mission.Tasks.Any(second =>
            first.Id != second.Id && MissionTaskGraph.AreWriteScopesDisjoint(first, second) &&
            !MissionTaskGraph.HasDependencyPath(mission.Tasks, first.Id, second.Id) &&
            !MissionTaskGraph.HasDependencyPath(mission.Tasks, second.Id, first.Id)));
        return parallel
            ? new("Team", mission.MaxConcurrency, "Independent tasks have disjoint write scopes.")
            : new("Solo", 1, "The plan has no independent tasks with disjoint write scopes.");
    }

    public static void EnsureDebateDispatch(MissionDto mission, string provider)
    {
        if (provider is not ("claude" or "codex"))
            throw new InvalidOperationException("Debate requires a provider with read-only planning support (Claude or Codex).");
        MissionAttemptDto[] attempts = mission.Tasks.SelectMany(task => task.Attempts).ToArray();
        if (attempts.Length >= 2) throw new InvalidOperationException("Debate is limited to two independent proposals.");
        if (attempts.Any(attempt => attempt.Provider.Equals(provider, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Choose a different provider for the independent proposal.");
    }
}
