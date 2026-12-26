namespace PocketPilot.Runtime.Orchestration;

/// <summary>Controls access to the experimental plan proposal and apply workflow.</summary>
public static class MissionPlannerRollout
{
    public const string EnvironmentVariable = "POCKETPILOT_MISSION_PLANNER_ENABLED";

    public static bool IsEnabled(string? value) => value == "1";

    public static void RequireEnabled(bool enabled)
    {
        if (!enabled)
            throw new InvalidOperationException($"Mission planner is disabled. Set {EnvironmentVariable}=1 and restart the runtime to enable it.");
    }
}
