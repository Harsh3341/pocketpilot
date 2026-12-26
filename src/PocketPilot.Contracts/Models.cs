using System.Text.Json;
using System.Text.Json.Serialization;

namespace PocketPilot.Contracts;
/// <summary>
/// Identifies whether a session has no active turn or is currently executing one.
/// The string enum values are part of the JSON contract.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SessionStatus
{
    Idle,
    Running,
}
/// <summary>
/// Describes a turn's lifecycle from execution through completion, failure, or interruption.
/// The string enum values are part of the JSON contract.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TurnStatus
{
    Running,
    Completed,
    Failed,
    Interrupted,
}
/// <summary>
/// Distinguishes approval requests from structured user questions.
/// The string enum values are part of the JSON contract.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DecisionKind
{
    Approval,
    Question,
}
/// <summary>
/// Records the allow or deny outcome for a pending approval.
/// The string enum values are part of the JSON contract.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ApprovalDecision
{
    Allow,
    Deny,
}
/// <summary>
/// Selects how much tool execution requires user approval for a session.
/// The string enum values are part of the JSON contract.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PermissionMode
{
    Supervised,
    AutoAcceptEdits,
    Auto,
    FullAccess,
}
/// <summary>
/// Indicates whether a session is planning or implementing a task.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AgentTaskMode
{
    Build,
    Plan,
}
/// <summary>
/// Tracks progress for one step in a task plan.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PlanStepStatus
{
    Pending,
    InProgress,
    Completed,
}
/// <summary>
/// One durable, user-editable step in a session plan.
/// </summary>
public sealed record TaskPlanItemDto(string Id, string Text, PlanStepStatus Status = PlanStepStatus.Pending);
/// <summary>
/// The persisted plan associated with one agent session.
/// </summary>
public sealed record TaskPlanDto(string SessionId, IReadOnlyList<TaskPlanItemDto> Items, DateTimeOffset UpdatedAt);
/// <summary>
/// Saves a session's ordered task plan.
/// </summary>
public sealed record SaveTaskPlanRequest(string SessionId, IReadOnlyList<TaskPlanItemDto> Items);
/// <summary>
/// Controls whether a follow-up turn waits in a queue or steers the active turn.
/// The string enum values are part of the JSON contract.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FollowUpMode
{
    Queue,
    Steer,
}
/// <summary>
/// Describes a turn waiting to run for a session, including its prompt and optional model settings.
/// </summary>
public sealed record QueuedTurnDto(
    string Id,
    string SessionId,
    string Prompt,
    DateTimeOffset QueuedAt,
    TurnModelOptionsDto? ModelOptions = null);
/// <summary>
/// Holds optional model and reasoning-effort overrides for one turn.
/// </summary>
public sealed record TurnModelOptionsDto(string? Model = null, string? Effort = null);
/// <summary>
/// Describes a provider model and the reasoning efforts it supports.
/// </summary>
public sealed record ProviderModelDto(
    string Id,
    string Name,
    IReadOnlyList<string> Efforts,
    string? DefaultEffort = null);
/// <summary>
/// Reports usage and reset timing for one provider quota window.
/// </summary>
public sealed record ProviderLimitWindowDto(
    string Name,
    double UsedPercent,
    DateTimeOffset? ResetsAt,
    int? WindowDurationMinutes = null);
/// <summary>
/// Groups a provider's quota windows with retrieval time and optional availability status.
/// </summary>
public sealed record ProviderLimitsDto(
    string Provider,
    IReadOnlyList<ProviderLimitWindowDto> Windows,
    DateTimeOffset RetrievedAt,
    string? Status = null);
/// <summary>
/// Stores a workspace-scoped approval rule for a tool and optional input pattern.
/// </summary>
public sealed record ApprovalRuleDto(
    string Id,
    string WorkspacePath,
    string ToolName,
    string? Pattern,
    DateTimeOffset CreatedAt);
/// <summary>
/// Reports whether resolving a decision succeeded, was repeated, missed, or arrived after expiry.
/// The string enum values are part of the JSON contract.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DecisionResolutionStatus
{
    Resolved,
    AlreadyResolved,
    NotFound,
    Expired,
}
/// <summary>
/// Identifies a persisted workspace and its allowed root directory.
/// </summary>
public sealed record WorkspaceDto(
    string Id,
    string Name,
    string RootPath,
    DateTimeOffset CreatedAt);
/// <summary>
/// Describes a provider session, its workspace, engine identity, state, and interaction modes.
/// </summary>
public sealed record SessionDto(
    string Id,
    string ShortId,
    string WorkspaceId,
    string Provider,
    string Cwd,
    string? EngineSessionId,
    string Title,
    SessionStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    PermissionMode PermissionMode = PermissionMode.Supervised,
    AgentTaskMode TaskMode = AgentTaskMode.Build)
{
    /// <summary>
    /// Builds a display label from provider, workspace folder, and short session ID.
    /// </summary>
    public string Label
    {
        get
        {
            string folder = Path.GetFileName(Cwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return $"{Provider}:{folder} #{ShortId}";
        }
    }
}
/// <summary>
/// Describes one prompt execution and its final text, error, timing, and usage when available.
/// </summary>
public sealed record TurnDto(
    string Id,
    string SessionId,
    string Prompt,
    TurnStatus Status,
    string? AssistantText,
    string? Error,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    TurnUsageDto? Usage = null);
/// <summary>
/// Reports token and cost totals attributed to one model within a turn.
/// </summary>
public sealed record ModelUsageDto(
    string Model,
    long InputTokens,
    long OutputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    decimal? CostUsd,
    long? ContextWindowTokens);
/// <summary>
/// Normalizes token, cost, model, and context usage for one turn.
/// </summary>
public sealed record TurnUsageDto(
    long InputTokens,
    long OutputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    decimal? CostUsd,
    string? Model,
    long? ContextUsedTokens,
    long? ContextWindowTokens,
    IReadOnlyList<ModelUsageDto>? Models = null);
/// <summary>
/// Aggregates token usage, optional cost, and turn count over a reporting scope.
/// </summary>
public sealed record UsageTotalsDto(
    long InputTokens,
    long OutputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    decimal? CostUsd,
    int TurnCount);
/// <summary>
/// Associates aggregate usage and context information with one session.
/// </summary>
public sealed record SessionUsageDto(
    string SessionId,
    string SessionLabel,
    string Provider,
    string WorkspaceId,
    UsageTotalsDto Totals,
    long? ContextUsedTokens,
    long? ContextWindowTokens,
    string? Model);
/// <summary>
/// Associates aggregate usage with a model and its provider.
/// </summary>
public sealed record ModelUsageTotalsDto(
    string Model,
    string Provider,
    UsageTotalsDto Totals);
/// <summary>
/// Reports aggregate usage for one calendar date.
/// </summary>
public sealed record DailyUsageDto(
    string Date,
    UsageTotalsDto Totals);
/// <summary>
/// Summarizes workspace usage with per-session, per-model, and daily breakdowns.
/// </summary>
public sealed record WorkspaceUsageDto(
    string WorkspaceId,
    string WorkspaceName,
    int Days,
    UsageTotalsDto Totals,
    IReadOnlyList<SessionUsageDto> Sessions,
    IReadOnlyList<ModelUsageTotalsDto> Models,
    IReadOnlyList<DailyUsageDto> Daily);
/// <summary>
/// Represents one selectable response and its supporting description.
/// </summary>
public sealed record QuestionOptionDto(string Label, string Description);
/// <summary>
/// Defines a provider question, its options, selection mode, and secret-field flag.
/// </summary>
public sealed record QuestionItemDto(
    string Question,
    string Header,
    bool MultiSelect,
    IReadOnlyList<QuestionOptionDto> Options,
    bool IsSecret = false);
/// <summary>
/// Associates a submitted answer with the question text it resolves.
/// </summary>
public sealed record QuestionAnswerDto(string Question, string Answer);
/// <summary>
/// Exposes a pending approval or question to local and remote decision surfaces.
/// </summary>
public sealed record PendingDecisionDto(
    string Id,
    string? SessionId,
    string? TurnId,
    DecisionKind Kind,
    string Source,
    string Cwd,
    string ToolName,
    JsonElement Payload,
    string? SessionLabel,
    bool HasSecretFields,
    DateTimeOffset CreatedAt);
/// <summary>
/// Returns the outcome and optional explanation from a decision-resolution attempt.
/// </summary>
public sealed record DecisionResolutionResult(
    DecisionResolutionStatus Status,
    string? Message = null);
/// <summary>
/// Describes a local file attached to a turn, including its media type and byte size.
/// </summary>
public sealed record AttachmentDto(
    string Path,
    string MediaType,
    string FileName,
    long Size)
{
    /// <summary>
    /// Returns the attachment size in a compact human-readable form.
    /// Values below 1 KiB are displayed in bytes, while larger values use binary-scaled units.
    /// The value is derived from <see cref="Size"/> and is not serialized separately.
    /// </summary>
    public string SizeLabel => FormatSize(Size);
    /// <summary>
    /// Formats a byte count using B, KB, or MB units.
    /// Binary scaling is used, so each unit after bytes represents 1024 of the prior unit.
    /// Values in KB and MB are rounded to one decimal place when needed.
    /// </summary>
    /// <param name="bytes">The non-negative byte count to display.</param>
    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes / (1024.0 * 1024.0):0.#} MB";
    }
}
/// <summary>
/// Provides the provider session identifier, working directory, and preview needed to resume a saved session.
/// </summary>
public sealed record SavedSessionInfoDto(
    string Provider,
    string EngineSessionId,
    string Cwd,
    string Preview,
    DateTimeOffset UpdatedAt);
/// <summary>
/// Summarizes the running local runtime and the providers, channels, and work it currently tracks.
/// </summary>
public sealed record RuntimeStatusDto(
    string Version,
    int ProcessId,
    DateTimeOffset StartedAt,
    int WorkspaceCount,
    int SessionCount,
    int ActiveTurnCount,
    int PendingDecisionCount,
    IReadOnlyList<string> Providers,
    IReadOnlyList<string> Channels,
    bool AwayModeEnabled = false,
    bool MissionPlannerEnabled = false);
/// <summary>
/// Reports whether Away Mode is enabled and how many summary items are waiting.
/// </summary>
public sealed record AwayModeStateDto(
    bool Enabled,
    DateTimeOffset? EnabledAt,
    int QueuedSummaryCount);
/// <summary>
/// Represents one event retained for the user's While You Were Away summary.
/// </summary>
public sealed record AwaySummaryItemDto(
    string Id,
    string Kind,
    string? SessionId,
    string? SessionLabel,
    string Summary,
    DateTimeOffset Timestamp);
/// <summary>
/// Returns Away Mode state and the events accumulated since it was enabled.
/// </summary>
public sealed record AwaySummaryDto(
    bool AwayModeEnabled,
    DateTimeOffset? Since,
    IReadOnlyList<AwaySummaryItemDto> Items);
/// <summary>
/// Reports credential backend and configured key names without returning secret values.
/// </summary>
public sealed record CredentialStoreStatusDto(
    string Backend,
    IReadOnlyList<string> ConfiguredKeys);
/// <summary>
/// Requests a new provider session in an allowed working directory.
/// </summary>
public sealed record CreateSessionRequest(
    string Provider,
    string Cwd,
    string? EngineSessionId = null,
    string? Title = null,
    string? ChannelType = null,
    string? ChannelPeerId = null,
    PermissionMode? PermissionMode = null);
/// <summary>
/// Requests attaching a PocketPilot session to an existing provider session.
/// </summary>
public sealed record AttachSessionRequest(
    string? Provider,
    string EngineSessionId,
    string? ChannelType = null,
    string? ChannelPeerId = null);
/// <summary>
/// Requests a new turn with optional file input and model overrides.
/// </summary>
public sealed record StartTurnRequest(
    string SessionId,
    string Prompt,
    bool Announced = false,
    AttachmentDto? Attachment = null,
    TurnModelOptionsDto? ModelOptions = null);
/// <summary>
/// Describes a local process and workspace to hand off into an agent session.
/// </summary>
public sealed record HandoffRequestDto(
    string SessionId,
    string Cwd,
    int Pid,
    string? Engine = null);
/// <summary>
/// Reports whether a process handoff succeeded and includes the created session when available.
/// </summary>
public sealed record HandoffResultDto(
    bool Ok,
    string Message,
    SessionDto? Session = null);
