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
        public required PendingDecisionDto Decision { get; init; }
        public required TaskCompletionSource<ApprovalDecision> Tcs { get; init; }
        public CancellationTokenSource TimerCts { get; } = new();
        public bool Resolved { get; set; }
    }

    private sealed class PendingQuestion
    {
        public required PendingDecisionDto Decision { get; init; }
        public required IReadOnlyList<QuestionItemDto> Questions { get; init; }
        public required TaskCompletionSource<IReadOnlyList<QuestionAnswerDto>?> Tcs { get; init; }
        public CancellationTokenSource TimerCts { get; } = new();
        public bool Resolved { get; set; }
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, PendingApproval> _approvals = new();
    private readonly Dictionary<string, PendingQuestion> _questions = new();
    private readonly HashSet<string> _resolvedIds = new();

    public async Task<ApprovalDecision> RequestApprovalAsync(
        ApprovalRequestContext request,
        CancellationToken ct = default)
    {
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

    public DecisionResolutionResult ResolveApproval(string decisionId, ApprovalDecision decision, string resolvedBy)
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

        string statusText = decision == ApprovalDecision.Allow
            ? $"Approved from {actor}"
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
