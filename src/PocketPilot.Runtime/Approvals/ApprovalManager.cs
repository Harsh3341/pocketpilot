using System.Security.Cryptography;
using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;

namespace PocketPilot.Runtime.Approvals;

/// <summary>
/// Runtime-owned coordinator for tool approvals and structured user questions.
/// Guarantees single-resolution semantics across all connected clients (IDE, CLI, Telegram, etc.).
/// </summary>
public sealed class ApprovalManager(
    SqliteSessionStore store,
    RuntimeEventBus eventBus,
    int timeoutSec) : IApprovalService
{
    private sealed class PendingApproval
    {
        /// <summary>
        /// Immutable approval details published to clients and persisted by the store.
        /// </summary>
        public required PendingDecisionDto Decision { get; init; }
        /// <summary>
        /// Completes the provider's wait when a client resolves or the request expires.
        /// </summary>
        public required TaskCompletionSource<ApprovalDecision> Tcs { get; init; }
        /// <summary>
        /// Cancels the timeout task after resolution.
        /// </summary>
        public CancellationTokenSource TimerCts { get; } = new();
        /// <summary>
        /// Guards the single-resolution transition under the manager lock.
        /// </summary>
        public bool Resolved { get; set; }
    }

    private sealed class PendingQuestion
    {
        /// <summary>
        /// Immutable question decision details published to clients and persisted by the store.
        /// </summary>
        public required PendingDecisionDto Decision { get; init; }
        /// <summary>
        /// Question items presented to every connected client.
        /// </summary>
        public required IReadOnlyList<QuestionItemDto> Questions { get; init; }
        /// <summary>
        /// Completes the provider's wait with answers, skip, cancellation, or timeout.
        /// </summary>
        public required TaskCompletionSource<IReadOnlyList<QuestionAnswerDto>?> Tcs { get; init; }
        /// <summary>
        /// Cancels the timeout task after resolution.
        /// </summary>
        public CancellationTokenSource TimerCts { get; } = new();
        /// <summary>
        /// Guards the single-resolution transition under the manager lock.
        /// </summary>
        public bool Resolved { get; set; }
    }

    private static readonly HashSet<string> FileEditTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "Edit", "Write", "MultiEdit", "NotebookEdit", "apply_patch",
        "write_to_file", "replace_file_content", "multi_replace_file_content",
        "file_edit", "edit_file", "write_file",
    };

    private readonly object _lock = new();
    private readonly Dictionary<string, PendingApproval> _approvals = new();
    private readonly Dictionary<string, PendingQuestion> _questions = new();
    private readonly HashSet<string> _resolvedIds = new();
    /// <summary>
    /// Requests approval, applying configured session and project auto-allow policies first.
    /// Interactive requests persist and publish before waiting for one client to resolve them.
    /// Cancellation and timeout both fail closed to denial.
    /// </summary>
    public async Task<ApprovalDecision> RequestApprovalAsync(
        ApprovalRequestContext request,
        CancellationToken ct = default)
    {
        string? autoAllowReason = request.Source == "mission-candidate" ? null : EvaluateAutoAllowReason(request);
        if (autoAllowReason is not null)
        {
            string autoId = NewId();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            PendingDecisionDto autoDto = new PendingDecisionDto(
                autoId,
                request.SessionId,
                request.TurnId,
                DecisionKind.Approval,
                request.Source,
                request.Cwd,
                request.ToolName,
                request.ToolInput.ValueKind == JsonValueKind.Undefined ? JsonDocument.Parse("{}").RootElement.Clone() : request.ToolInput.Clone(),
                request.SessionLabel,
                HasSecretFields: false,
                now);
            store.InsertDecision(autoDto);
            store.ResolveDecision(autoId, "approved", autoAllowReason, "{\"decision\":\"Allow\",\"auto\":true}");
            eventBus.Publish(new ApprovalResolvedEvent(
                autoId,
                request.SessionId,
                request.TurnId,
                ApprovalDecision.Allow,
                autoAllowReason,
                $"Auto-approved ({autoAllowReason}): {request.ToolName}",
                now));
            return ApprovalDecision.Allow;
        }

        string id = NewId();
        PendingDecisionDto dto = new PendingDecisionDto(
            id,
            request.SessionId,
            request.TurnId,
            DecisionKind.Approval,
            request.Source,
            request.Cwd,
            request.ToolName,
            request.ToolInput.ValueKind == JsonValueKind.Undefined ? JsonDocument.Parse("{}").RootElement.Clone() : request.ToolInput.Clone(),
            request.SessionLabel,
            HasSecretFields: false,
            DateTimeOffset.UtcNow);

        PendingApproval pending = new PendingApproval
        {
            Decision = dto,
            Tcs = new TaskCompletionSource<ApprovalDecision>(TaskCreationOptions.RunContinuationsAsynchronously),
        };

        lock (_lock) _approvals[id] = pending;
        store.InsertDecision(dto);
        eventBus.Publish(new ApprovalRequestedEvent(dto, DateTimeOffset.UtcNow));

        _ = ExpireApprovalAsync(pending);
        using CancellationTokenRegistration reg = ct.Register(() =>
            CompleteApproval(pending, ApprovalDecision.Deny, "runtime", "Session stopped", "cancelled"));

        return await pending.Tcs.Task;
    }
    /// <summary>
    /// Publishes a structured question request and waits for a client response.
    /// An empty question list returns null without creating a pending decision.
    /// Cancellation and timeout resolve the request without answers.
    /// </summary>
    public async Task<IReadOnlyList<QuestionAnswerDto>?> AskQuestionsAsync(
        ApprovalRequestContext request,
        IReadOnlyList<QuestionItemDto> questions,
        bool hasSecretFields,
        CancellationToken ct = default)
    {
        if (questions.Count == 0)
            return null;

        string id = NewId();
        PendingDecisionDto dto = new PendingDecisionDto(
            id,
            request.SessionId,
            request.TurnId,
            DecisionKind.Question,
            request.Source,
            request.Cwd,
            request.ToolName,
            request.ToolInput.ValueKind == JsonValueKind.Undefined ? JsonDocument.Parse("{}").RootElement.Clone() : request.ToolInput.Clone(),
            request.SessionLabel,
            hasSecretFields,
            DateTimeOffset.UtcNow);

        PendingQuestion pending = new PendingQuestion
        {
            Decision = dto,
            Questions = questions,
            Tcs = new TaskCompletionSource<IReadOnlyList<QuestionAnswerDto>?>(TaskCreationOptions.RunContinuationsAsynchronously),
        };

        lock (_lock) _questions[id] = pending;
        store.InsertDecision(dto);
        eventBus.Publish(new QuestionAskedEvent(dto, questions, DateTimeOffset.UtcNow));

        _ = ExpireQuestionAsync(pending);
        using CancellationTokenRegistration reg = ct.Register(() =>
            CompleteQuestion(pending, null, "runtime", "Session stopped", "cancelled"));

        return await pending.Tcs.Task;
    }
    /// <summary>
    /// Returns unresolved approvals and questions in creation order.
    /// The result is a snapshot taken while holding the manager lock.
    /// </summary>
    public IReadOnlyList<PendingDecisionDto> ListPending()
    {
        lock (_lock)
        {
            return _approvals.Values.Select(p => p.Decision)
                .Concat(_questions.Values.Select(q => q.Decision))
                .OrderBy(d => d.CreatedAt)
                .ToList();
        }
    }
    /// <summary>
    /// Attempts to resolve an active approval and reports whether this call won the race.
    /// The first resolver completes the pending task and publishes the resolution event.
    /// <paramref name="alwaysAllowInProject"/> stores a tool rule only for an allowed decision.
    /// </summary>
    public DecisionResolutionResult ResolveApproval(
        string decisionId,
        ApprovalDecision decision,
        string resolvedBy,
        bool alwaysAllowInProject = false)
    {
        string actor = string.IsNullOrWhiteSpace(resolvedBy) ? "client" : resolvedBy.Trim();
        PendingApproval? pending;
        lock (_lock)
        {
            if (!_approvals.TryGetValue(decisionId, out pending))
            {
                if (_resolvedIds.Contains(decisionId))
                    return new DecisionResolutionResult(DecisionResolutionStatus.AlreadyResolved, "Approval was already handled.");
                string? persisted = store.GetDecisionStatus(decisionId);
                return persisted is not null
                    ? new DecisionResolutionResult(DecisionResolutionStatus.AlreadyResolved, $"Approval already {persisted}.")
                    : new DecisionResolutionResult(DecisionResolutionStatus.NotFound, "Approval not found.");
            }
        }

        if (decision == ApprovalDecision.Allow && alwaysAllowInProject &&
            !string.IsNullOrWhiteSpace(pending.Decision.Cwd) &&
            !string.IsNullOrWhiteSpace(pending.Decision.ToolName))
        {
            store.UpsertApprovalRule(pending.Decision.Cwd, pending.Decision.ToolName);
        }

        string statusText = decision == ApprovalDecision.Allow
            ? (alwaysAllowInProject ? $"Approved from {actor} (always allowed in project)" : $"Approved from {actor}")
            : $"Denied from {actor}";
        bool won = CompleteApproval(
            pending,
            decision,
            actor,
            statusText,
            decision == ApprovalDecision.Allow ? "approved" : "denied");

        return won
            ? new DecisionResolutionResult(DecisionResolutionStatus.Resolved, statusText)
            : new DecisionResolutionResult(DecisionResolutionStatus.AlreadyResolved, "Approval was already handled.");
    }
    /// <summary>
    /// Lists persisted approval rules, optionally restricted to one workspace.
    /// Patterned rules remain visible even though this manager only auto-matches exact tool rules.
    /// </summary>
    public IReadOnlyList<ApprovalRuleDto> ListApprovalRules(string? workspacePath = null)
        => store.ListApprovalRules(workspacePath);
    /// <summary>
    /// Deletes one persisted project approval rule by identifier.
    /// Returns false when the rule does not exist.
    /// </summary>
    public bool DeleteApprovalRule(string ruleId)
        => store.DeleteApprovalRule(ruleId);

    private string? EvaluateAutoAllowReason(ApprovalRequestContext request)
    {
        if (!string.IsNullOrWhiteSpace(request.SessionId))
        {
            SessionDto? session = store.GetSession(request.SessionId);
            if (session is not null)
            {
                if (session.PermissionMode == PermissionMode.FullAccess)
                    return "policy:full-access";
                if (session.PermissionMode == PermissionMode.AutoAcceptEdits && IsFileEditTool(request.ToolName))
                    return "policy:auto-accept-edits";
            }
        }

        if (!string.IsNullOrWhiteSpace(request.Cwd) &&
            !string.IsNullOrWhiteSpace(request.ToolName) &&
            store.HasMatchingApprovalRule(request.Cwd, request.ToolName))
        {
            return "policy:project-rule";
        }

        return null;
    }

    private static bool IsFileEditTool(string toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName)) return false;
        if (FileEditTools.Contains(toolName.Trim())) return true;
        string lower = toolName.Trim().ToLowerInvariant();
        return lower.Contains("edit") || lower.Contains("write_file") || lower.Contains("patch");
    }
    /// <summary>
    /// Attempts to resolve an active structured question and reports whether this call won.
    /// An empty or null answer list records the question as skipped.
    /// The first resolver publishes the resolution event to every client.
    /// </summary>
    public DecisionResolutionResult ResolveQuestion(
        string decisionId,
        IReadOnlyList<QuestionAnswerDto>? answers,
        string resolvedBy)
    {
        string actor = string.IsNullOrWhiteSpace(resolvedBy) ? "client" : resolvedBy.Trim();
        PendingQuestion? pending;
        lock (_lock)
        {
            if (!_questions.TryGetValue(decisionId, out pending))
            {
                if (_resolvedIds.Contains(decisionId))
                    return new DecisionResolutionResult(DecisionResolutionStatus.AlreadyResolved, "Question was already handled.");
                string? persisted = store.GetDecisionStatus(decisionId);
                return persisted is not null
                    ? new DecisionResolutionResult(DecisionResolutionStatus.AlreadyResolved, $"Question already {persisted}.")
                    : new DecisionResolutionResult(DecisionResolutionStatus.NotFound, "Question not found.");
            }
        }

        bool hasAnswers = answers is { Count: > 0 };
        string statusText = hasAnswers
            ? $"Answered from {actor}"
            : $"Skipped from {actor}";
        bool won = CompleteQuestion(
            pending,
            hasAnswers ? answers : null,
            actor,
            statusText,
            hasAnswers ? "answered" : "skipped");

        return won
            ? new DecisionResolutionResult(DecisionResolutionStatus.Resolved, statusText)
            : new DecisionResolutionResult(DecisionResolutionStatus.AlreadyResolved, "Question was already handled.");
    }
    /// <summary>
    /// Denies pending approvals and cancels questions belonging to a stopped session.
    /// Resolution is idempotent when another client has already handled an item.
    /// </summary>
    public void CancelForSession(string sessionId, string reason)
    {
        List<PendingApproval> approvals;
        List<PendingQuestion> questions;
        lock (_lock)
        {
            approvals = _approvals.Values
                .Where(p => string.Equals(p.Decision.SessionId, sessionId, StringComparison.Ordinal))
                .ToList();
            questions = _questions.Values
                .Where(q => string.Equals(q.Decision.SessionId, sessionId, StringComparison.Ordinal))
                .ToList();
        }

        foreach (PendingApproval a in approvals)
            CompleteApproval(a, ApprovalDecision.Deny, "runtime", reason, "cancelled");
        foreach (PendingQuestion q in questions)
            CompleteQuestion(q, null, "runtime", reason, "cancelled");
    }
    /// <summary>
    /// Fails all currently pending approvals and questions during runtime shutdown.
    /// Concurrent resolutions that already won remain unchanged.
    /// </summary>
    public void CancelAll(string reason)
    {
        List<PendingApproval> approvals;
        List<PendingQuestion> questions;
        lock (_lock)
        {
            approvals = _approvals.Values.ToList();
            questions = _questions.Values.ToList();
        }

        foreach (PendingApproval a in approvals)
            CompleteApproval(a, ApprovalDecision.Deny, "runtime", reason, "cancelled");
        foreach (PendingQuestion q in questions)
            CompleteQuestion(q, null, "runtime", reason, "cancelled");
    }

    private async Task ExpireApprovalAsync(PendingApproval pending)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(timeoutSec), pending.TimerCts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        CompleteApproval(pending, ApprovalDecision.Deny, "timeout", "No answer in time - denied", "expired");
    }

    private async Task ExpireQuestionAsync(PendingQuestion pending)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(timeoutSec), pending.TimerCts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        CompleteQuestion(pending, null, "timeout", "No answer in time", "expired");
    }

    private bool CompleteApproval(
        PendingApproval pending,
        ApprovalDecision decision,
        string resolvedBy,
        string statusText,
        string persistedStatus)
    {
        lock (_lock)
        {
            if (pending.Resolved) return false;
            pending.Resolved = true;
            _approvals.Remove(pending.Decision.Id);
            _resolvedIds.Add(pending.Decision.Id);
        }

        pending.TimerCts.Cancel();
        pending.TimerCts.Dispose();
        store.ResolveDecision(
            pending.Decision.Id,
            persistedStatus,
            resolvedBy,
            JsonSerializer.Serialize(new { decision = decision.ToString().ToLowerInvariant() }));
        pending.Tcs.TrySetResult(decision);
        eventBus.Publish(new ApprovalResolvedEvent(
            pending.Decision.Id,
            pending.Decision.SessionId,
            pending.Decision.TurnId,
            decision,
            resolvedBy,
            statusText,
            DateTimeOffset.UtcNow));
        return true;
    }

    private bool CompleteQuestion(
        PendingQuestion pending,
        IReadOnlyList<QuestionAnswerDto>? answers,
        string resolvedBy,
        string statusText,
        string persistedStatus)
    {
        lock (_lock)
        {
            if (pending.Resolved) return false;
            pending.Resolved = true;
            _questions.Remove(pending.Decision.Id);
            _resolvedIds.Add(pending.Decision.Id);
        }

        pending.TimerCts.Cancel();
        pending.TimerCts.Dispose();
        store.ResolveDecision(
            pending.Decision.Id,
            persistedStatus,
            resolvedBy,
            answers is null ? null : JsonSerializer.Serialize(answers));
        pending.Tcs.TrySetResult(answers);
        eventBus.Publish(new QuestionResolvedEvent(
            pending.Decision.Id,
            pending.Decision.SessionId,
            pending.Decision.TurnId,
            answers,
            resolvedBy,
            statusText,
            DateTimeOffset.UtcNow));
        return true;
    }

    private static string NewId()
    {
        Span<byte> bytes = stackalloc byte[4];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
