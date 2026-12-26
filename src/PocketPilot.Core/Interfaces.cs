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
    /// Session whose provider work is being executed.
    /// Its identifiers and working directory scope emitted events and process startup.
    /// The provider must not substitute another runtime session.
    /// </summary>
    public required SessionDto Session { get; init; }
    /// <summary>
    /// PocketPilot turn identifier attached to events emitted during this run.
    /// It distinguishes this turn from other turns in the same session.
    /// Providers should pass it through unchanged when publishing turn events.
    /// </summary>
    public required string TurnId { get; init; }
    /// <summary>
    /// User prompt sent to the provider for this turn.
    /// Attachment content, when present, is supplied separately in <see cref="Attachment"/>.
    /// Provider adapters should preserve the prompt text supplied by the runtime.
    /// </summary>
    public required string Prompt { get; init; }
    /// <summary>
    /// Optional image or file input associated with the prompt.
    /// A missing value means the turn contains text input only.
    /// Adapters translate this contract into the provider's native attachment format.
    /// </summary>
    public AttachmentDto? Attachment { get; init; }
    /// <summary>
    /// Optional per-turn model and reasoning overrides selected by the caller.
    /// A missing value leaves provider configuration in control of those choices.
    /// Adapters may apply only options supported by their backend.
    /// </summary>
    public TurnModelOptionsDto? ModelOptions { get; init; }
    /// <summary>
    /// Callback used to report the provider's resumable engine session identifier.
    /// The runtime persists it to resume later turns with the same backend session.
    /// Providers call it when the identifier is first created or becomes available.
    /// </summary>
    public required Action<string> OnEngineSessionId { get; init; }
    /// <summary>
    /// Callback used to publish the backend's active turn identifier.
    /// The runtime uses this value when requesting interruption of provider work.
    /// Passing <see langword="null"/> clears a previously reported identifier.
    /// </summary>
    public required Action<string?> OnProviderTurnId { get; init; }
    /// <summary>
    /// Reports whether the runtime has requested that this turn stop.
    /// Providers should check it while processing long-running work or streamed output.
    /// The supplied cancellation token remains the primary asynchronous cancellation signal.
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
/// Optional provider capability for listing supported model choices and reasoning efforts.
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
