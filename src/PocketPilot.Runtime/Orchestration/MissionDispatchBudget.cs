using PocketPilot.Contracts;

namespace PocketPilot.Runtime.Orchestration;

/// <summary>Limits new dispatches using durable attempts and wall time since the first attempt.</summary>
public static class MissionDispatchBudget
{
    public static string? GetExhaustion(MissionDto mission, DateTimeOffset now)
    {
        MissionAttemptDto[] attempts = mission.Tasks.SelectMany(task => task.Attempts).ToArray();
        if (mission.MaxDispatchTurns is int turns && attempts.Length >= turns)
            return $"Mission dispatch limit of {turns} turns has been reached.";
        if (mission.MaxElapsedSeconds is int seconds && attempts.Length > 0 &&
            now - attempts.Min(attempt => attempt.StartedAt) >= TimeSpan.FromSeconds(seconds))
            return $"Mission elapsed time limit of {seconds} seconds has been reached.";
        return null;
    }
}
