using System.Text.Json;
using PocketPilot.Contracts;

namespace PocketPilot.Core;

/// <summary>
/// Sink that receives structured events from an agent provider during a turn.
/// </summary>
public interface ITurnEventSink
{
    void Publish(RuntimeEvent runtimeEvent);
}

/// <summary>
/// Context passed to an agent provider when executing one turn.
/// </summary>
public sealed class ProviderTurnContext
{
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public required SessionDto Session { get; init; }
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public required string TurnId { get; init; }
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public required string Prompt { get; init; }
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public AttachmentDto? Attachment { get; init; }
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public TurnModelOptionsDto? ModelOptions { get; init; }
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public required Action<string> OnEngineSessionId { get; init; }
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public required Action<string?> OnProviderTurnId { get; init; }
    /// <summary>
    /// Gets, sets, or exposes the init member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public required Func<bool> IsStopRequested { get; init; }
}

/// <summary>
/// Adapter for a coding agent CLI or RPC backend (e.g., Claude Code, Codex).
/// </summary>
public interface IAgentProvider : IAsyncDisposable
{
    string Name { get; }

    Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct);
    Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default);
    Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default);
    Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default);
}
/// <summary>
/// Defines the IAgentModelCatalog contract for PocketPilot components.
/// Implementations provide the behavior required by its callers.
/// </summary>
public interface IAgentModelCatalog
{
    Task<IReadOnlyList<ProviderModelDto>> ListModelsAsync(CancellationToken ct = default);
}

/// <summary>
/// Optional live quota information exposed by providers that supply it.
/// </summary>
public interface IAgentUsageLimits
{
    Task<ProviderLimitsDto?> GetUsageLimitsAsync(CancellationToken ct = default);
}

/// <summary>
/// Optional messaging or remote-control channel adapter (Telegram, Discord, Slack, etc.).
/// </summary>
public interface IChannelAdapter : IAsyncDisposable
{
    string Name { get; }
    Task StartAsync(CancellationToken ct);
    Task StopAsync(CancellationToken ct);
}

/// <summary>
/// Manages project paths, allowed roots, and workspace records.
/// </summary>
public interface IWorkspaceService
{
    IReadOnlyList<string> AllowedRoots { get; }
    string ResolveProjectPath(string input);
    bool IsPathAllowed(string path);
    IReadOnlyList<string> DiscoverProjectDirectories(int max = 20);
    Task<WorkspaceDto> EnsureWorkspaceAsync(string path, CancellationToken ct = default);
    Task<IReadOnlyList<WorkspaceDto>> ListWorkspacesAsync(CancellationToken ct = default);
}

/// <summary>
/// Request context for an approval or structured user question.
/// </summary>
public sealed record ApprovalRequestContext(
    string Source,
    string Cwd,
    string ToolName,
    JsonElement ToolInput,
    string? SessionId = null,
    string? TurnId = null,
    string? EngineSessionId = null,
    string? SessionLabel = null);

/// <summary>
/// Runtime-owned approval and question coordinator.
/// </summary>
public interface IApprovalService
{
    Task<ApprovalDecision> RequestApprovalAsync(ApprovalRequestContext request, CancellationToken ct = default);
    Task<IReadOnlyList<QuestionAnswerDto>?> AskQuestionsAsync(
        ApprovalRequestContext request,
        IReadOnlyList<QuestionItemDto> questions,
        bool hasSecretFields,
        CancellationToken ct = default);
    IReadOnlyList<PendingDecisionDto> ListPending();
    DecisionResolutionResult ResolveApproval(string decisionId, ApprovalDecision decision, string resolvedBy, bool alwaysAllowInProject = false);
    DecisionResolutionResult ResolveQuestion(string decisionId, IReadOnlyList<QuestionAnswerDto>? answers, string resolvedBy);
    IReadOnlyList<ApprovalRuleDto> ListApprovalRules(string? workspacePath = null);
    bool DeleteApprovalRule(string ruleId);
    void CancelForSession(string sessionId, string reason);
    void CancelAll(string reason);
}
