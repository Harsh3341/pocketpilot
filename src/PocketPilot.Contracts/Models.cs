using System.Text.Json;
using System.Text.Json.Serialization;

namespace PocketPilot.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SessionStatus
{
    Idle,
    Running,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TurnStatus
{
    Running,
    Completed,
    Failed,
    Interrupted,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DecisionKind
{
    Approval,
    Question,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ApprovalDecision
{
    Allow,
    Deny,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PermissionMode
{
    Supervised,
    AutoAcceptEdits,
    Auto,
    FullAccess,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FollowUpMode
{
    Queue,
    Steer,
}

public sealed record QueuedTurnDto(
    string Id,
    string SessionId,
    string Prompt,
    DateTimeOffset QueuedAt,
    TurnModelOptionsDto? ModelOptions = null);

public sealed record TurnModelOptionsDto(string? Model = null, string? Effort = null);

public sealed record ProviderModelDto(
    string Id,
    string Name,
    IReadOnlyList<string> Efforts,
    string? DefaultEffort = null);

public sealed record ProviderLimitWindowDto(
    string Name,
    double UsedPercent,
    DateTimeOffset? ResetsAt,
    int? WindowDurationMinutes = null);

public sealed record ProviderLimitsDto(
    string Provider,
    IReadOnlyList<ProviderLimitWindowDto> Windows,
    DateTimeOffset RetrievedAt,
    string? Status = null);

public sealed record ApprovalRuleDto(
    string Id,
    string WorkspacePath,
    string ToolName,
    string? Pattern,
    DateTimeOffset CreatedAt);

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DecisionResolutionStatus
{
    Resolved,
    AlreadyResolved,
    NotFound,
    Expired,
}

public sealed record WorkspaceDto(
    string Id,
    string Name,
    string RootPath,
    DateTimeOffset CreatedAt);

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
    PermissionMode PermissionMode = PermissionMode.Supervised)
{
    public string Label
    {
        get
        {
            string folder = Path.GetFileName(Cwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return $"{Provider}:{folder} #{ShortId}";
        }
    }
}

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

public sealed record ModelUsageDto(
    string Model,
    long InputTokens,
    long OutputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    decimal? CostUsd,
    long? ContextWindowTokens);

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

public sealed record UsageTotalsDto(
    long InputTokens,
    long OutputTokens,
    long CacheReadTokens,
    long CacheWriteTokens,
    decimal? CostUsd,
    int TurnCount);

public sealed record SessionUsageDto(
    string SessionId,
    string SessionLabel,
    string Provider,
    string WorkspaceId,
    UsageTotalsDto Totals,
    long? ContextUsedTokens,
    long? ContextWindowTokens,
    string? Model);

public sealed record ModelUsageTotalsDto(
    string Model,
    string Provider,
    UsageTotalsDto Totals);

public sealed record DailyUsageDto(
    string Date,
    UsageTotalsDto Totals);

public sealed record WorkspaceUsageDto(
    string WorkspaceId,
    string WorkspaceName,
    int Days,
    UsageTotalsDto Totals,
    IReadOnlyList<SessionUsageDto> Sessions,
    IReadOnlyList<ModelUsageTotalsDto> Models,
    IReadOnlyList<DailyUsageDto> Daily);

public sealed record QuestionOptionDto(string Label, string Description);

public sealed record QuestionItemDto(
    string Question,
    string Header,
    bool MultiSelect,
    IReadOnlyList<QuestionOptionDto> Options,
    bool IsSecret = false);

public sealed record QuestionAnswerDto(string Question, string Answer);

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

public sealed record DecisionResolutionResult(
    DecisionResolutionStatus Status,
    string? Message = null);

public sealed record AttachmentDto(
    string Path,
    string MediaType,
    string FileName,
    long Size)
{
    public string SizeLabel => FormatSize(Size);

    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes / (1024.0 * 1024.0):0.#} MB";
    }
}

public sealed record SavedSessionInfoDto(
    string Provider,
    string EngineSessionId,
    string Cwd,
    string Preview,
    DateTimeOffset UpdatedAt);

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

public sealed record AwayModeStateDto(
    bool Enabled,
    DateTimeOffset? EnabledAt,
    int QueuedSummaryCount);

public sealed record AwaySummaryItemDto(
    string Id,
    string Kind,
    string? SessionId,
    string? SessionLabel,
    string Summary,
    DateTimeOffset Timestamp);

public sealed record AwaySummaryDto(
    bool AwayModeEnabled,
    DateTimeOffset? Since,
    IReadOnlyList<AwaySummaryItemDto> Items);

public sealed record CredentialStoreStatusDto(
    string Backend,
    IReadOnlyList<string> ConfiguredKeys);

public sealed record CreateSessionRequest(
    string Provider,
    string Cwd,
    string? EngineSessionId = null,
    string? Title = null,
    string? ChannelType = null,
    string? ChannelPeerId = null,
    PermissionMode? PermissionMode = null);

public sealed record AttachSessionRequest(
    string? Provider,
    string EngineSessionId,
    string? ChannelType = null,
    string? ChannelPeerId = null);

public sealed record StartTurnRequest(
    string SessionId,
    string Prompt,
    bool Announced = false,
    AttachmentDto? Attachment = null,
    TurnModelOptionsDto? ModelOptions = null);

public sealed record HandoffRequestDto(
    string SessionId,
    string Cwd,
    int Pid,
    string? Engine = null);

public sealed record HandoffResultDto(
    bool Ok,
    string Message,
    SessionDto? Session = null);
