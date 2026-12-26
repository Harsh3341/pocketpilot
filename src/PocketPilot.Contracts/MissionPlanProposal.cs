namespace PocketPilot.Contracts;

/// <summary>A draft task. Effort is an estimate in minutes, not a dispatch limit.</summary>
public sealed record ProposedMissionTask(
    string Id,
    string Name,
    string Role,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<string> WriteScope,
    IReadOnlyList<string> RequiredChecks,
    int EstimatedMinutes,
    IReadOnlyList<string> Permissions);

public sealed record MissionPlanProposal(IReadOnlyList<ProposedMissionTask> Tasks);

public sealed record ValidateMissionPlanRequest(string MissionId, MissionPlanProposal Proposal);
public sealed record ApplyMissionPlanRequest(string MissionId, MissionPlanProposal Proposal,
    long ExpectedSequence, bool ApproveScopeExpansion);

public sealed record ProposeMissionPlanRequest(string MissionId, string Template,
    IReadOnlyList<string> WriteScope, IReadOnlyList<string> RequiredChecks);

public sealed record MissionPlanValidation(
    bool IsValid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> ApprovalReasons,
    IReadOnlyList<string> DependencyOrder)
{
    public bool RequiresExpansionApproval => ApprovalReasons.Count > 0;
    public long? MissionSequence { get; init; }
}
