namespace PocketPilot.Contracts;

/// <summary>
/// Request to have a second coding agent independently review changes from a source session.
/// </summary>
public sealed record CrossAgentReviewRequest(
    string SourceSessionId,
    string ReviewerProvider,
    string? Instructions = null,
    string? MissionId = null,
    int ReviewPage = 1);

/// <summary>
/// Result of launching a cross-agent review turn.
/// </summary>
public sealed record CrossAgentReviewResultDto(
    SessionDto ReviewerSession,
    TurnDto ReviewTurn,
    string DiffSummaryPreview);

/// <summary>
/// Specification for one member of a coordinated multi-agent team.
/// </summary>
public sealed record TeamMemberSpecDto(
    string Role,
    string Provider,
    string Prompt,
    bool UseWorktree = false,
    string? BranchName = null);

/// <summary>
/// Request to launch multiple agents in parallel on a workspace.
/// </summary>
public sealed record StartAgentTeamRequest(
    string WorkspacePath,
    string TeamName,
    IReadOnlyList<TeamMemberSpecDto> Members);

/// <summary>
/// One launched member session + turn within an agent team run.
/// </summary>
public sealed record TeamMemberRunDto(
    string Role,
    string Provider,
    SessionDto Session,
    TurnDto Turn,
    string? WorktreeBranch);

/// <summary>
/// Result of launching an agent team run.
/// </summary>
public sealed record AgentTeamRunDto(
    string Id,
    string TeamName,
    string WorkspacePath,
    IReadOnlyList<TeamMemberRunDto> Members,
    DateTimeOffset CreatedAt);
