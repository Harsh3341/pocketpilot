namespace PocketPilot.Contracts;

public sealed record CreateMissionRequest(string WorkspacePath, string Goal, string Mode = "Auto", string? RequestId = null, int MaxConcurrency = 1, int? MaxDispatchTurns = null, int? MaxElapsedSeconds = null);
public sealed record WrapSessionMissionRequest(string SessionId, string WorkspacePath, string Goal, string Mode = "Auto");
public sealed record AddMissionTaskRequest(string MissionId, string Name, string Role, IReadOnlyList<string>? DependsOn = null, IReadOnlyList<string>? WriteScope = null, IReadOnlyList<string>? RequiredChecks = null, string? TaskId = null);
public sealed record StartMissionTaskRequest(string MissionId, string TaskId, string? Provider = null, bool UseWorktree = true);
public sealed record MissionTaskResultRequest(string MissionId, string TaskId, string Status, string? Summary = null);
public sealed record CancelMissionTaskRequest(string MissionId, string TaskId);
public sealed record MissionControlRequest(string MissionId, string? ApprovedPlanFingerprint = null);

/// <summary>Durable user goal coordinated by PocketPilot.</summary>
public sealed record MissionDto(
    string Id,
    string WorkspacePath,
    string Goal,
    string Status,
    string Mode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<MissionTaskDto> Tasks,
    long Sequence = 0,
    string? BaseCommit = null,
    string? Error = null,
    string? SourceSessionId = null)
{
    public int MaxConcurrency { get; init; } = 1;
    public int? MaxDispatchTurns { get; init; }
    public int? MaxElapsedSeconds { get; init; }
    public string? PlanFingerprint { get; init; }
    public IReadOnlyList<MissionEventDto> Events { get; init; } = [];
    public IReadOnlyList<GitFileChangeDto> BaselineChanges { get; init; } = [];
    public DateTimeOffset? BaselineCapturedAt { get; init; }
    public IReadOnlyList<MissionVerificationCheckDto> VerificationChecks { get; init; } = [];
    public MissionCandidateDto? CurrentCandidate { get; init; }
    public MissionIntegrationCandidateDto? IntegrationCandidate { get; init; }
}

/// <summary>Source revision and pre-existing Git changes captured before mission work begins.</summary>
public sealed record MissionBaselineDto(
    string? BaseCommit,
    IReadOnlyList<GitFileChangeDto> PreExistingChanges);

/// <summary>One durable, ordered event in a mission's history.</summary>
public sealed record MissionEventDto(
    long Sequence,
    string Kind,
    string Status,
    string Message,
    DateTimeOffset CreatedAt,
    string? TaskId = null);

/// <summary>Incremental mission event response with resynchronization metadata.</summary>
public sealed record MissionEventBatchDto(
    IReadOnlyList<MissionEventDto> Events,
    long LatestSequence,
    bool RequiresSnapshot);

/// <summary>One dependency-aware unit of work in a mission.</summary>
public sealed record MissionTaskDto(
    string Id,
    string MissionId,
    string Name,
    string Role,
    string Status,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<string> WriteScope,
    IReadOnlyList<string> RequiredChecks,
    IReadOnlyList<MissionAttemptDto> Attempts,
    string? Summary = null)
{
    public int? EstimatedMinutes { get; init; }
}

/// <summary>One provider execution attempt for a mission task.</summary>
public sealed record MissionAttemptDto(
    string Id,
    string TaskId,
    int Number,
    string Provider,
    string Status,
    DateTimeOffset StartedAt,
    string? SessionId = null,
    string? TurnId = null,
    string? WorktreePath = null,
    DateTimeOffset? CompletedAt = null,
    string? Failure = null)
{
    public IReadOnlyList<MissionAttemptFileDto> ChangedFiles { get; init; } = [];
    public TurnUsageDto? Usage { get; init; }
}

/// <summary>A workspace path changed by one mission attempt.</summary>
public sealed record MissionAttemptFileDto(
    string Path,
    string Status,
    int? Additions = null,
    int? Deletions = null);

/// <summary>Revision-scoped evidence gathered while completing a mission.</summary>
public sealed record MissionEvidenceDto(
    string Id,
    string MissionId,
    string Kind,
    string Status,
    string Revision,
    DateTimeOffset RecordedAt,
    string? TaskId = null,
    string? AttemptId = null,
    string? Description = null,
    int? ExitCode = null);

/// <summary>Request to persist a verification check against one immutable mission candidate.</summary>
public sealed record AddMissionVerificationCheckRequest(
    string MissionId,
    string CandidateId,
    string Command,
    string WorkingDirectory,
    string Status,
    int? ExitCode = null,
    DateTimeOffset? StartedAt = null,
    DateTimeOffset? CompletedAt = null,
    string? SanitizedOutput = null);

/// <summary>One verification check result associated with a specific mission candidate.</summary>
public sealed record MissionVerificationCheckDto(
    string Id,
    string MissionId,
    string CandidateId,
    string Command,
    string WorkingDirectory,
    string Status,
    int? ExitCode,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset RecordedAt,
    string? SanitizedOutput);

/// <summary>Current identity of the mission's main-workspace or isolated-worktree candidate.</summary>
public sealed record MissionCandidateDto(
    string MissionId,
    string CandidateId,
    string ExecutionTarget,
    string WorkingDirectory,
    string? Commit,
    string DiffHash,
    DateTimeOffset CapturedAt);

/// <summary>Isolated candidate assembled from the completed mission task outputs.</summary>
public sealed record MissionIntegrationCandidateDto(
    string MissionId,
    string? WorkingDirectory,
    string Status,
    DateTimeOffset CreatedAt,
    IReadOnlyList<MissionAttemptFileDto> Files,
    string? Error = null);

/// <summary>Request to record verification evidence against the runtime's current mission candidate.</summary>
public sealed record RecordMissionVerificationCheckRequest(
    string MissionId,
    string Command,
    string Status,
    int? ExitCode = null,
    DateTimeOffset? StartedAt = null,
    DateTimeOffset? CompletedAt = null,
    string? Output = null);

/// <summary>Runs one prepared check locally against the ready integration candidate.</summary>
public sealed record RunMissionVerificationCheckRequest(
    string MissionId,
    string Command,
    int TimeoutSeconds = 120,
    string? OperationId = null,
    string? CandidateId = null);

public sealed record CancelMissionVerificationRequest(string MissionId, string OperationId);

/// <summary>Requests a shared inbox decision for one current candidate.</summary>
public sealed record RequestMissionCandidateApproval(string MissionId, string CandidateId);
public sealed record ApplyMissionCandidateRequest(string MissionId, string CandidateId);
