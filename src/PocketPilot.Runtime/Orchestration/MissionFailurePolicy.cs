using PocketPilot.Contracts;

namespace PocketPilot.Runtime.Orchestration;

public enum MissionFailureKind
{
    Transient,
    Verification,
    Interrupted,
    Unknown
}

public sealed record MissionRepairDecision(bool Allowed, string Reason);

/// <summary>Bounds repair attempts and prevents replay when the outcome of an external action is uncertain.</summary>
public static class MissionFailurePolicy
{
    public const int DefaultRepairAttempts = 2;

    public static MissionFailureKind ClassifyTurn(TurnStatus? status)
        => status == TurnStatus.Interrupted ? MissionFailureKind.Interrupted : MissionFailureKind.Unknown;

    public static MissionFailureKind ClassifyCheck(MissionVerificationCheckDto check)
        => check.Status == "Failed" && check.ExitCode is int and not 0
            ? MissionFailureKind.Verification : MissionFailureKind.Unknown;

    public static MissionTaskDto? FindCheckOwner(MissionDto mission, string command)
    {
        MissionTaskDto[] owners = mission.Tasks.Where(task => task.RequiredChecks.Contains(command, StringComparer.Ordinal)).ToArray();
        return owners.Length == 1 ? owners[0] : null;
    }

    public static MissionRepairDecision EvaluateRepair(IReadOnlyList<MissionAttemptDto> attempts)
    {
        MissionAttemptDto[] failed = attempts.Where(attempt => attempt.Status == "Failed").OrderBy(attempt => attempt.Number).ToArray();
        if (failed.Length >= DefaultRepairAttempts + 1)
            return new(false, "The repair limit has been reached. Review the failure and revise the task before continuing.");
        if (failed.Length >= 2 && !string.IsNullOrWhiteSpace(failed[^1].Failure) &&
            Normalize(failed[^1].Failure!) == Normalize(failed[^2].Failure ?? ""))
            return new(false, "The same failure occurred twice. Review the task and provide direction before continuing.");
        return new(true, "A repair attempt is available.");
    }

    public static bool CanAutomaticallyRetry(MissionFailureKind kind, bool confirmedNoExternalAction)
        => kind == MissionFailureKind.Transient && confirmedNoExternalAction;

    private static string Normalize(string failure)
        => string.Join(' ', failure.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
}
