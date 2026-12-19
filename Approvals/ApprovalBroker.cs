using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PocketPilot.Telegram;

namespace PocketPilot.Approvals;

/// <summary>One tool call waiting for a phone decision.</summary>
public sealed record ApprovalRequest(
    string Source,
    string Cwd,
    string ToolName,
    JsonElement ToolInput,
    string? SessionLabel = null);

public enum ApprovalDecision
{
    Allow,
    Deny,
}

/// <summary>Answers collected for a structured question request.</summary>
public sealed record QuestionOutcome(IReadOnlyList<(string Question, string Answer)> Answers);

/// <summary>Sends approval and question requests to Telegram and waits for a response.</summary>
public sealed class ApprovalBroker(
    TelegramClient telegram,
    string chatId,
    string allowedUserId,
    int timeoutSec)
{
    private sealed class Pending
    {
        public required string Id;
        public required string BaseHtml;
        public required TaskCompletionSource<ApprovalDecision> Tcs;
        public long? MessageId;
        public string? FinalHtml;
        public bool Resolved;
        public CancellationTokenSource TimerCts = new();
    }

    /// <summary>What the user picked for one question: option indexes and/or custom text.</summary>
    private sealed class Selection
    {
        public SortedSet<int> Options { get; } = new();
        public string? Custom { get; set; }
        public bool Skipped { get; set; }
        public bool HasAnswer => Options.Count > 0 || !string.IsNullOrWhiteSpace(Custom);
    }

    private sealed class PendingQuestion
    {
        public required string Id;
        public required string HeaderHtml;
        public required IReadOnlyList<QuestionItem> Questions;
        public required Selection[] Selections;
        public required TaskCompletionSource<QuestionOutcome?> Tcs;
        public long? MessageId;
        public int Index;
        public bool Resolved;
        public CancellationTokenSource TimerCts = new();
    }

    private sealed record TextWait(string QuestionId, int QuestionIndex);

    private readonly object _lock = new();
    private readonly Dictionary<string, Pending> _pending = new();
    private readonly Dictionary<string, PendingQuestion> _questions = new();
    private readonly Dictionary<string, TextWait> _textWaits = new();
    private readonly Dictionary<string, DateTimeOffset> _handled = new();

    private string ChatUserKey => chatId + "|" + allowedUserId;

    /// <summary>Sends a prompt and waits for allow or deny.</summary>
    public async Task<ApprovalDecision> RequestAsync(ApprovalRequest request, CancellationToken ct = default)
    {
        string id = NewId();
        string baseHtml = ApprovalFormatter.BuildHtml(
            request.Source, request.Cwd, request.ToolName, request.ToolInput, request.SessionLabel);

        Pending pending = new Pending
        {
            Id = id,
            BaseHtml = baseHtml,
            Tcs = new TaskCompletionSource<ApprovalDecision>(TaskCreationOptions.RunContinuationsAsynchronously),
        };

        lock (_lock) _pending[id] = pending;
        _ = ExpireAsync(pending);

        using CancellationTokenRegistration registration = ct.Register(() => Complete(pending, ApprovalDecision.Deny, "Session stopped", "Cancelled"));

        object markup = new
        {
            inline_keyboard = new[]
            {
                new[]
                {
                    new { text = "Approve", callback_data = $"a:{id}" },
                    new { text = "Deny", callback_data = $"d:{id}" },
                },
            },
        };

        try
        {
            TelegramSentMessage sent = await telegram.SendMessageAsync(chatId, baseHtml, "HTML", markup, ct);
            lock (_lock) pending.MessageId = sent.MessageId;
            if (pending.FinalHtml is not null)
                await EditFinalAsync(pending);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Error($"Could not send approval {id} to Telegram: {ex.Message}");
            Complete(pending, ApprovalDecision.Deny, "Telegram unavailable - denied", "Denied");
        }

        return await pending.Tcs.Task;
    }

    /// <summary>Sends structured questions to Telegram and waits for the answers.</summary>
    public async Task<QuestionOutcome?> AskQuestionsAsync(ApprovalRequest request, CancellationToken ct = default)
    {
        List<QuestionItem> questions = QuestionFormatter.Parse(request.ToolInput);
        if (questions.Count == 0 || questions.Any(q => q.Options.Count is 0 or > 12))
            return null;

        PendingQuestion pending = new PendingQuestion
        {
            Id = NewId(),
            HeaderHtml = QuestionFormatter.BuildHeader(request.Source, request.Cwd, request.SessionLabel),
            Questions = questions,
            Selections = questions.Select(_ => new Selection()).ToArray(),
            Tcs = new TaskCompletionSource<QuestionOutcome?>(TaskCreationOptions.RunContinuationsAsynchronously),
        };

        lock (_lock) _questions[pending.Id] = pending;
        _ = ExpireQuestionAsync(pending);

        using CancellationTokenRegistration registration =
            ct.Register(() => CompleteQuestion(pending, null, "Session stopped"));

        try
        {
            TelegramSentMessage sent = await telegram.SendMessageAsync(
                chatId, RenderCurrentQuestion(pending), "HTML", BuildQuestionMarkup(pending), ct);
            lock (_lock) pending.MessageId = sent.MessageId;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Error($"Could not send question {pending.Id} to Telegram: {ex.Message}");
            CompleteQuestion(pending, null, "Telegram unavailable");
        }

        return await pending.Tcs.Task;
    }

    /// <summary>
    /// Consumes a chat message as the custom answer while a question waits for typed input.
    /// Returns true when the message was used.
    /// </summary>
    public bool TryHandleTextInput(TelegramMessage message)
    {
        if (message.Photo is { Count: > 0 } || message.Document is not null) return false;
        string? text = message.Text?.Trim();
        if (message.From is null || string.IsNullOrEmpty(text)) return false;
        if (text.StartsWith('/')) return false;
        if (!string.Equals(message.From.Id.ToString(), allowedUserId, StringComparison.Ordinal) ||
            !string.Equals(message.Chat.Id.ToString(), chatId, StringComparison.Ordinal))
            return false;

        PendingQuestion? pending;
        TextWait? wait;
        lock (_lock)
        {
            if (!_textWaits.Remove(ChatUserKey, out wait)) return false;
            if (!_questions.TryGetValue(wait.QuestionId, out pending) || pending.Resolved) return false;
            Selection selection = pending.Selections[wait.QuestionIndex];
            selection.Options.Clear();
            selection.Custom = text;
            selection.Skipped = false;
        }

        _ = AdvanceAsync(pending, wait.QuestionIndex);
        return true;
    }

    /// <summary>Applies an Approve, Deny, or question button press.</summary>
    public async Task HandleCallbackAsync(TelegramCallbackQuery query)
    {
        if (query.From is null || query.Message is null)
            return;

        if (!string.Equals(query.From.Id.ToString(), allowedUserId, StringComparison.Ordinal) ||
            !string.Equals(query.Message.Chat.Id.ToString(), chatId, StringComparison.Ordinal))
        {
            await telegram.AnswerCallbackQueryAsync(query.Id, "Not allowed");
            return;
        }

        string data = query.Data ?? "";

        if (data.StartsWith("q:", StringComparison.Ordinal) ||
            data.StartsWith("qd:", StringComparison.Ordinal) ||
            data.StartsWith("qs:", StringComparison.Ordinal) ||
            data.StartsWith("qt:", StringComparison.Ordinal))
        {
            await HandleQuestionCallbackAsync(query, data);
            return;
        }

        if (data.Length < 10 || (data[0] != 'a' && data[0] != 'd') || data[1] != ':')
        {
            await telegram.AnswerCallbackQueryAsync(query.Id, "Unknown action");
            return;
        }

        string id = data[2..];
        Pending? pending;
        lock (_lock) _pending.TryGetValue(id, out pending);

        if (pending is null)
        {
            await telegram.AnswerCallbackQueryAsync(query.Id, "Already handled or expired");
            return;
        }

        bool allow = data[0] == 'a';
        await telegram.AnswerCallbackQueryAsync(query.Id, allow ? "Approved" : "Denied");
        Complete(pending, allow ? ApprovalDecision.Allow : ApprovalDecision.Deny,
            allow ? "Approved from Telegram" : "Denied from Telegram",
            allow ? "Approved" : "Denied");
    }

    /// <summary>Handles option, Done, Skip and Type answer buttons.</summary>
    private async Task HandleQuestionCallbackAsync(TelegramCallbackQuery query, string data)
    {
        string[] parts = data.Split(':');
        if (parts.Length != 4 ||
            !int.TryParse(parts[2], out int questionIndex) ||
            !int.TryParse(parts[3], out int value))
        {
            await telegram.AnswerCallbackQueryAsync(query.Id, "Unknown action");
            return;
        }

        string action = parts[0];
        string id = parts[1];
        PendingQuestion? pending;
        lock (_lock) _questions.TryGetValue(id, out pending);
        if (pending is null)
        {
            await telegram.AnswerCallbackQueryAsync(query.Id, "Already handled or expired");
            return;
        }

        if (questionIndex < 0 || questionIndex >= pending.Questions.Count)
        {
            await telegram.AnswerCallbackQueryAsync(query.Id, "Unknown action");
            return;
        }

        QuestionItem question = pending.Questions[questionIndex];
        Selection selection = pending.Selections[questionIndex];

        if (action == "q")
        {
            if (value < 0 || value >= question.Options.Count)
            {
                await telegram.AnswerCallbackQueryAsync(query.Id, "Unknown option");
                return;
            }

            if (question.MultiSelect)
            {
                lock (_lock)
                {
                    selection.Custom = null;
                    selection.Skipped = false;
                    if (!selection.Options.Add(value)) selection.Options.Remove(value);
                }
                await telegram.AnswerCallbackQueryAsync(query.Id);
                await RefreshQuestionMessageAsync(pending);
                return;
            }

            lock (_lock)
            {
                selection.Custom = null;
                selection.Skipped = false;
                selection.Options.Clear();
                selection.Options.Add(value);
            }
            await telegram.AnswerCallbackQueryAsync(query.Id);
            await AdvanceAsync(pending, questionIndex);
            return;
        }

        if (action == "qd")
        {
            bool any;
            lock (_lock) any = selection.HasAnswer;
            if (!any)
            {
                await telegram.AnswerCallbackQueryAsync(query.Id, "Pick at least one option first");
                return;
            }
            await telegram.AnswerCallbackQueryAsync(query.Id);
            await AdvanceAsync(pending, questionIndex);
            return;
        }

        if (action == "qs")
        {
            lock (_lock)
            {
                selection.Custom = null;
                selection.Options.Clear();
                selection.Skipped = true;
            }
            await telegram.AnswerCallbackQueryAsync(query.Id, "Skipped");
            await AdvanceAsync(pending, questionIndex);
            return;
        }

        if (action == "qt")
        {
            lock (_lock) _textWaits[ChatUserKey] = new TextWait(id, questionIndex);
            await telegram.AnswerCallbackQueryAsync(query.Id, "Type your answer in the chat");
            return;
        }

        await telegram.AnswerCallbackQueryAsync(query.Id, "Unknown action");
    }

    /// <summary>Moves to the next unanswered question, or completes the request.</summary>
    private async Task AdvanceAsync(PendingQuestion pending, int answeredIndex)
    {
        int next = -1;
        lock (_lock)
        {
            if (pending.Resolved) return;
            int count = pending.Questions.Count;
            for (int step = 1; step <= count; step++)
            {
                int candidate = (answeredIndex + step) % count;
                Selection selection = pending.Selections[candidate];
                if (!selection.HasAnswer && !selection.Skipped)
                {
                    next = candidate;
                    break;
                }
            }
            if (next >= 0) pending.Index = next;
        }

        if (next >= 0)
        {
            await RefreshQuestionMessageAsync(pending);
            return;
        }

        QuestionOutcome? outcome = BuildOutcome(pending);
        CompleteQuestion(pending, outcome, "Skipped - no answer selected",
            outcome is null ? null : "<b>Answered</b> from Telegram");
    }

    /// <summary>Builds the answer list from whatever the user selected.</summary>
    private QuestionOutcome? BuildOutcome(PendingQuestion pending)
    {
        List<(string Question, string Answer)> answers = new();
        lock (_lock)
        {
            for (int i = 0; i < pending.Questions.Count; i++)
            {
                QuestionItem q = pending.Questions[i];
                Selection selection = pending.Selections[i];
                if (!selection.HasAnswer) continue;

                string answer = !string.IsNullOrWhiteSpace(selection.Custom)
                    ? selection.Custom!
                    : string.Join(", ", selection.Options
                        .Where(x => x >= 0 && x < q.Options.Count)
                        .Select(x => q.Options[x].Label));
                if (answer.Length > 0) answers.Add((q.Question, answer));
            }
        }
        return answers.Count == 0 ? null : new QuestionOutcome(answers);
    }

    /// <summary>Renders the question currently shown on the message.</summary>
    private string RenderCurrentQuestion(PendingQuestion pending)
    {
        lock (_lock)
        {
            return QuestionFormatter.RenderPrompt(
                pending.HeaderHtml,
                pending.Questions[pending.Index],
                pending.Index,
                pending.Questions.Count,
                pending.Selections[pending.Index].Options);
        }
    }

    /// <summary>Builds the inline keyboard for the current question.</summary>
    private object BuildQuestionMarkup(PendingQuestion pending)
    {
        List<List<object>> rows = new();
        lock (_lock)
        {
            QuestionItem question = pending.Questions[pending.Index];
            Selection selection = pending.Selections[pending.Index];

            for (int i = 0; i < question.Options.Count; i++)
            {
                bool isPicked = question.MultiSelect && selection.Options.Contains(i);
                string label = (isPicked ? "✓ " : "") + TruncateButton(question.Options[i].Label);
                rows.Add(new List<object>
                {
                    new { text = label, callback_data = $"q:{pending.Id}:{pending.Index}:{i}" },
                });
            }

            List<object> actions = new();
            if (question.MultiSelect)
                actions.Add(new { text = "Done", callback_data = $"qd:{pending.Id}:{pending.Index}:0" });
            actions.Add(new { text = "Type answer", callback_data = $"qt:{pending.Id}:{pending.Index}:0" });
            if (pending.Questions.Count > 1)
                actions.Add(new { text = "Skip", callback_data = $"qs:{pending.Id}:{pending.Index}:0" });
            rows.Add(actions);
        }
        return new { inline_keyboard = rows };
    }

    /// <summary>Shortens an option label so it fits a Telegram button.</summary>
    private static string TruncateButton(string label)
        => label.Length <= 48 ? label : label[..47] + "…";

    /// <summary>Reloads the question message in place.</summary>
    private async Task RefreshQuestionMessageAsync(PendingQuestion pending)
    {
        long? messageId;
        string html;
        object markup;
        lock (_lock)
        {
            if (pending.Resolved || pending.MessageId is null) return;
            messageId = pending.MessageId;
            html = QuestionFormatter.RenderPrompt(
                pending.HeaderHtml,
                pending.Questions[pending.Index],
                pending.Index,
                pending.Questions.Count,
                pending.Selections[pending.Index].Options);
            markup = BuildQuestionMarkup(pending);
        }

        try
        {
            await telegram.EditMessageTextAsync(chatId, messageId.Value, html, "HTML", markup);
        }
        catch (Exception ex)
        {
            Log.Debug($"Could not edit question message: {ex.Message}");
        }
    }

    /// <summary>Cancels an unanswered question after the approval timeout.</summary>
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
        CompleteQuestion(pending, null, "No answer in time");
    }

    /// <summary>Resolves a pending question exactly once and updates its message.</summary>
    private void CompleteQuestion(PendingQuestion pending, QuestionOutcome? outcome, string failureStatus, string? successStatus = null)
    {
        string finalHtml;
        long? messageId;
        lock (_lock)
        {
            if (pending.Resolved) return;
            pending.Resolved = true;
            _questions.Remove(pending.Id);
            _handled[pending.Id] = DateTimeOffset.UtcNow;
            if (_textWaits.TryGetValue(ChatUserKey, out TextWait? wait) && wait.QuestionId == pending.Id)
                _textWaits.Remove(ChatUserKey);
            messageId = pending.MessageId;

            string statusHtml = outcome is not null
                ? (successStatus ?? "<b>Answered</b> from Telegram")
                : $"<b>{WebUtility.HtmlEncode(failureStatus)}</b>";
            string?[] answers = new string?[pending.Questions.Count];
            if (outcome is not null)
            {
                for (int i = 0; i < pending.Questions.Count; i++)
                {
                    QuestionItem q = pending.Questions[i];
                    Selection selection = pending.Selections[i];
                    if (!selection.HasAnswer) continue;
                    answers[i] = !string.IsNullOrWhiteSpace(selection.Custom)
                        ? selection.Custom
                        : string.Join(", ", selection.Options
                            .Where(x => x >= 0 && x < q.Options.Count)
                            .Select(x => q.Options[x].Label));
                }
            }
            finalHtml = QuestionFormatter.RenderFinal(pending.HeaderHtml, pending.Questions, answers, statusHtml);
        }

        pending.TimerCts.Cancel();
        pending.Tcs.TrySetResult(outcome);
        if (messageId is not null)
            _ = EditQuestionFinalAsync(messageId.Value, finalHtml);
    }

    /// <summary>Replaces the question message with the final answer summary.</summary>
    private async Task EditQuestionFinalAsync(long messageId, string html)
    {
        try
        {
            await telegram.EditMessageTextAsync(chatId, messageId, html, "HTML");
        }
        catch (Exception ex)
        {
            Log.Debug($"Could not edit question message: {ex.Message}");
        }
    }

    /// <summary>Denies all pending requests when the bot stops.</summary>
    public void CancelAll(string reason)
    {
        List<Pending> all;
        List<PendingQuestion> questions;
        lock (_lock)
        {
            all = _pending.Values.ToList();
            questions = _questions.Values.ToList();
        }
        foreach (Pending pending in all)
            Complete(pending, ApprovalDecision.Deny, reason, "Cancelled");
        foreach (PendingQuestion pending in questions)
            CompleteQuestion(pending, null, reason);
    }

    /// <summary>Denies a request if nobody answers in time.</summary>
    private async Task ExpireAsync(Pending pending)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(timeoutSec), pending.TimerCts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        Complete(pending, ApprovalDecision.Deny, "No answer in time - denied", "Expired");
    }

    /// <summary>Resolves a pending approval exactly once.</summary>
    private void Complete(Pending pending, ApprovalDecision decision, string statusText, string answerText)
    {
        string? finalHtml;
        lock (_lock)
        {
            if (pending.Resolved) return;
            pending.Resolved = true;
            _pending.Remove(pending.Id);
            _handled[pending.Id] = DateTimeOffset.UtcNow;
            pending.FinalHtml = ApprovalFormatter.WithDecision(
                pending.BaseHtml,
                (decision == ApprovalDecision.Allow ? "<b>Approved</b> from Telegram" : $"<b>{statusText}</b>"));
            finalHtml = pending.FinalHtml;
        }

        pending.TimerCts.Cancel();
        pending.Tcs.TrySetResult(decision);
        _ = EditFinalAsync(pending);
    }

    /// <summary>Updates the approval message with the final result.</summary>
    private async Task EditFinalAsync(Pending pending)
    {
        long? messageId;
        string? html;
        lock (_lock)
        {
            messageId = pending.MessageId;
            html = pending.FinalHtml;
        }
        if (messageId is null || html is null) return;

        try
        {
            await telegram.EditMessageTextAsync(chatId, messageId.Value, html, "HTML");
        }
        catch (Exception ex)
        {
            Log.Debug($"Could not edit approval message: {ex.Message}");
        }
    }

    /// <summary>Creates a short random approval id.</summary>
    private static string NewId()
    {
        Span<byte> bytes = stackalloc byte[4];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
