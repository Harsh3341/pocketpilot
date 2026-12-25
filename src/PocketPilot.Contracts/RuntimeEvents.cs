using System.Text.Json.Serialization;

namespace PocketPilot.Contracts;
/// <summary>
/// Carries RuntimeEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(TurnStartedEvent), "turn_started")]
[JsonDerivedType(typeof(TextDeltaEvent), "text_delta")]
[JsonDerivedType(typeof(TurnUsageEvent), "turn_usage")]
[JsonDerivedType(typeof(ToolStartedEvent), "tool_started")]
[JsonDerivedType(typeof(ToolOutputDeltaEvent), "tool_output_delta")]
[JsonDerivedType(typeof(ToolCompletedEvent), "tool_completed")]
[JsonDerivedType(typeof(FileChangedEvent), "file_changed")]
[JsonDerivedType(typeof(ActivityNoteEvent), "activity_note")]
[JsonDerivedType(typeof(ApprovalRequestedEvent), "approval_requested")]
[JsonDerivedType(typeof(ApprovalResolvedEvent), "approval_resolved")]
[JsonDerivedType(typeof(QuestionAskedEvent), "question_asked")]
[JsonDerivedType(typeof(QuestionResolvedEvent), "question_resolved")]
[JsonDerivedType(typeof(TurnCompletedEvent), "turn_completed")]
[JsonDerivedType(typeof(TurnFailedEvent), "turn_failed")]
[JsonDerivedType(typeof(SessionUpdatedEvent), "session_updated")]
[JsonDerivedType(typeof(AwayModeChangedEvent), "away_mode_changed")]
[JsonDerivedType(typeof(GitStatusChangedEvent), "git_status_changed")]
[JsonDerivedType(typeof(TurnQueueUpdatedEvent), "turn_queue_updated")]
public abstract record RuntimeEvent(
    string? SessionId,
    string? TurnId,
    DateTimeOffset Timestamp);
/// <summary>
/// Carries TurnStartedEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record TurnStartedEvent(
    string SessionId,
    string TurnId,
    string Prompt,
    bool Announced,
    AttachmentDto? Attachment,
    DateTimeOffset Timestamp)
    : RuntimeEvent(SessionId, TurnId, Timestamp);
/// <summary>
/// Carries TextDeltaEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record TextDeltaEvent(
    string SessionId,
    string TurnId,
    string Delta,
    DateTimeOffset Timestamp)
    : RuntimeEvent(SessionId, TurnId, Timestamp);
/// <summary>
/// Carries TurnUsageEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record TurnUsageEvent(
    string SessionId,
    string TurnId,
    TurnUsageDto Usage,
    DateTimeOffset Timestamp)
    : RuntimeEvent(SessionId, TurnId, Timestamp);
/// <summary>
/// Carries ToolStartedEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record ToolStartedEvent(
    string SessionId,
    string TurnId,
    string ToolId,
    string ToolName,
    string Summary,
    string? Command,
    DateTimeOffset Timestamp)
    : RuntimeEvent(SessionId, TurnId, Timestamp);
/// <summary>
/// Carries ToolOutputDeltaEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record ToolOutputDeltaEvent(
    string SessionId,
    string TurnId,
    string ToolId,
    string TailOutput,
    DateTimeOffset Timestamp)
    : RuntimeEvent(SessionId, TurnId, Timestamp);
/// <summary>
/// Carries ToolCompletedEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record ToolCompletedEvent(
    string SessionId,
    string TurnId,
    string ToolId,
    bool IsError,
    string Summary,
    string? OutputTail,
    int? ExitCode,
    long? DurationMs,
    DateTimeOffset Timestamp)
    : RuntimeEvent(SessionId, TurnId, Timestamp);
/// <summary>
/// Carries FileChangedEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record FileChangedEvent(
    string SessionId,
    string TurnId,
    IReadOnlyList<string> Paths,
    string Status,
    DateTimeOffset Timestamp)
    : RuntimeEvent(SessionId, TurnId, Timestamp);
/// <summary>
/// Carries ActivityNoteEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record ActivityNoteEvent(
    string SessionId,
    string TurnId,
    string Message,
    DateTimeOffset Timestamp)
    : RuntimeEvent(SessionId, TurnId, Timestamp);
/// <summary>
/// Carries ApprovalRequestedEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record ApprovalRequestedEvent(
    PendingDecisionDto Decision,
    DateTimeOffset Timestamp)
    : RuntimeEvent(Decision.SessionId, Decision.TurnId, Timestamp);
/// <summary>
/// Carries ApprovalResolvedEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record ApprovalResolvedEvent(
    string DecisionId,
    string? SessionId,
    string? TurnId,
    ApprovalDecision Decision,
    string ResolvedBy,
    string StatusText,
    DateTimeOffset Timestamp)
    : RuntimeEvent(SessionId, TurnId, Timestamp);
/// <summary>
/// Carries QuestionAskedEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record QuestionAskedEvent(
    PendingDecisionDto Decision,
    IReadOnlyList<QuestionItemDto> Questions,
    DateTimeOffset Timestamp)
    : RuntimeEvent(Decision.SessionId, Decision.TurnId, Timestamp);
/// <summary>
/// Carries QuestionResolvedEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record QuestionResolvedEvent(
    string DecisionId,
    string? SessionId,
    string? TurnId,
    IReadOnlyList<QuestionAnswerDto>? Answers,
    string ResolvedBy,
    string StatusText,
    DateTimeOffset Timestamp)
    : RuntimeEvent(SessionId, TurnId, Timestamp);
/// <summary>
/// Carries TurnCompletedEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record TurnCompletedEvent(
    string SessionId,
    string TurnId,
    string? FinalText,
    DateTimeOffset Timestamp,
    TurnUsageDto? Usage = null)
    : RuntimeEvent(SessionId, TurnId, Timestamp);
/// <summary>
/// Carries TurnFailedEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record TurnFailedEvent(
    string SessionId,
    string TurnId,
    string Reason,
    bool Interrupted,
    DateTimeOffset Timestamp,
    TurnUsageDto? Usage = null)
    : RuntimeEvent(SessionId, TurnId, Timestamp);
/// <summary>
/// Carries SessionUpdatedEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record SessionUpdatedEvent(
    SessionDto Session,
    DateTimeOffset Timestamp)
    : RuntimeEvent(Session.Id, null, Timestamp);
/// <summary>
/// Carries AwayModeChangedEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record AwayModeChangedEvent(
    bool Enabled,
    DateTimeOffset? EnabledAt,
    DateTimeOffset Timestamp)
    : RuntimeEvent(null, null, Timestamp);
/// <summary>
/// Carries GitStatusChangedEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record GitStatusChangedEvent(
    string Cwd,
    GitStatusDto Status,
    DateTimeOffset Timestamp)
    : RuntimeEvent(null, null, Timestamp);
/// <summary>
/// Carries TurnQueueUpdatedEvent data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record TurnQueueUpdatedEvent(
    string SessionId,
    IReadOnlyList<QueuedTurnDto> Queue,
    DateTimeOffset Timestamp)
    : RuntimeEvent(SessionId, null, Timestamp);
