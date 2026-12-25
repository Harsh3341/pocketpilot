using System.Text.Json;
using System.Text.Json.Serialization;

namespace PocketPilot.Contracts;
/// <summary>
/// Lists the supported SessionStatus values.
/// Members identify states or choices used by PocketPilot.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SessionStatus
{
    Idle,
    Running,
}
/// <summary>
/// Lists the supported TurnStatus values.
/// Members identify states or choices used by PocketPilot.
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
/// Lists the supported DecisionKind values.
/// Members identify states or choices used by PocketPilot.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DecisionKind
{
    Approval,
    Question,
}
/// <summary>
/// Lists the supported ApprovalDecision values.
/// Members identify states or choices used by PocketPilot.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ApprovalDecision
{
    Allow,
    Deny,
}
/// <summary>
/// Lists the supported PermissionMode values.
/// Members identify states or choices used by PocketPilot.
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
/// Lists the supported FollowUpMode values.
/// Members identify states or choices used by PocketPilot.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FollowUpMode
{
    Queue,
    Steer,
}
/// <summary>
/// Carries QueuedTurnDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record QueuedTurnDto(
    string Id,
    string SessionId,
    string Prompt,
    DateTimeOffset QueuedAt,
    TurnModelOptionsDto? ModelOptions = null);
/// <summary>
/// Carries TurnModelOptionsDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record TurnModelOptionsDto(string? Model = null, string? Effort = null);
/// <summary>
/// Carries ProviderModelDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record ProviderModelDto(
    string Id,
    string Name,
    IReadOnlyList<string> Efforts,
    string? DefaultEffort = null);
/// <summary>
/// Carries ProviderLimitWindowDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record ProviderLimitWindowDto(
    string Name,
    double UsedPercent,
    DateTimeOffset? ResetsAt,
    int? WindowDurationMinutes = null);
/// <summary>
/// Carries ProviderLimitsDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record ProviderLimitsDto(
    string Provider,
    IReadOnlyList<ProviderLimitWindowDto> Windows,
    DateTimeOffset RetrievedAt,
    string? Status = null);
/// <summary>
/// Carries ApprovalRuleDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record ApprovalRuleDto(
    string Id,
    string WorkspacePath,
    string ToolName,
    string? Pattern,
    DateTimeOffset CreatedAt);
/// <summary>
/// Lists the supported DecisionResolutionStatus values.
/// Members identify states or choices used by PocketPilot.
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
/// Carries WorkspaceDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record WorkspaceDto(
    string Id,
    string Name,
    string RootPath,
    DateTimeOffset CreatedAt);
/// <summary>
/// Carries SessionDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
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
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
/// Carries TurnDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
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
/// Carries ModelUsageDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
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
/// Carries TurnUsageDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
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
/// Carries UsageTotalsDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record UsageTotalsDto(
    long InputTokens,
    long OutputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    decimal? CostUsd,
    int TurnCount);
/// <summary>
/// Carries SessionUsageDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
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
/// Carries ModelUsageTotalsDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record ModelUsageTotalsDto(
    string Model,
    string Provider,
    UsageTotalsDto Totals);
/// <summary>
/// Carries DailyUsageDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record DailyUsageDto(
    string Date,
    UsageTotalsDto Totals);
/// <summary>
/// Carries WorkspaceUsageDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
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
/// Carries QuestionOptionDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record QuestionOptionDto(string Label, string Description);
/// <summary>
/// Carries QuestionItemDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record QuestionItemDto(
    string Question,
    string Header,
    bool MultiSelect,
    IReadOnlyList<QuestionOptionDto> Options,
    bool IsSecret = false);
/// <summary>
/// Carries QuestionAnswerDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record QuestionAnswerDto(string Question, string Answer);
/// <summary>
/// Carries PendingDecisionDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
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
/// Carries DecisionResolutionResult data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record DecisionResolutionResult(
    DecisionResolutionStatus Status,
    string? Message = null);
/// <summary>
/// Carries AttachmentDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record AttachmentDto(
    string Path,
    string MediaType,
    string FileName,
    long Size)
{
    /// <summary>
    /// Gets, sets, or exposes the SizeLabel member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public string SizeLabel => FormatSize(Size);
    /// <summary>
    /// Performs the FormatSize operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes / (1024.0 * 1024.0):0.#} MB";
    }
}
/// <summary>
/// Carries SavedSessionInfoDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record SavedSessionInfoDto(
    string Provider,
    string EngineSessionId,
    string Cwd,
    string Preview,
    DateTimeOffset UpdatedAt);
/// <summary>
/// Carries RuntimeStatusDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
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
    bool AwayModeEnabled = false);
/// <summary>
/// Carries AwayModeStateDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record AwayModeStateDto(
    bool Enabled,
    DateTimeOffset? EnabledAt,
    int QueuedSummaryCount);
/// <summary>
/// Carries AwaySummaryItemDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record AwaySummaryItemDto(
    string Id,
    string Kind,
    string? SessionId,
    string? SessionLabel,
    string Summary,
    DateTimeOffset Timestamp);
/// <summary>
/// Carries AwaySummaryDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record AwaySummaryDto(
    bool AwayModeEnabled,
    DateTimeOffset? Since,
    IReadOnlyList<AwaySummaryItemDto> Items);
/// <summary>
/// Carries CredentialStoreStatusDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record CredentialStoreStatusDto(
    string Backend,
    IReadOnlyList<string> ConfiguredKeys);
/// <summary>
/// Carries CreateSessionRequest data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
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
/// Carries AttachSessionRequest data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record AttachSessionRequest(
    string? Provider,
    string EngineSessionId,
    string? ChannelType = null,
    string? ChannelPeerId = null);
/// <summary>
/// Carries StartTurnRequest data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record StartTurnRequest(
    string SessionId,
    string Prompt,
    bool Announced = false,
    AttachmentDto? Attachment = null,
    TurnModelOptionsDto? ModelOptions = null);
/// <summary>
/// Carries HandoffRequestDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record HandoffRequestDto(
    string SessionId,
    string Cwd,
    int Pid,
    string? Engine = null);
/// <summary>
/// Carries HandoffResultDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record HandoffResultDto(
    bool Ok,
    string Message,
    SessionDto? Session = null);
