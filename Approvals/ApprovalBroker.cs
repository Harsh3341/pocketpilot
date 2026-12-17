using System.Security.Cryptography;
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

/// <summary>Sends approval requests to Telegram and waits for a button press.</summary>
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

    private readonly object _lock = new();
    private readonly Dictionary<string, Pending> _pending = new();
    private readonly Dictionary<string, DateTimeOffset> _handled = new();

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

    /// <summary>Applies an Approve or Deny button press.</summary>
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

    /// <summary>Denies all pending requests when the bot stops.</summary>
    public void CancelAll(string reason)
    {
        List<Pending> all;
        lock (_lock) all = _pending.Values.ToList();
        foreach (Pending pending in all)
            Complete(pending, ApprovalDecision.Deny, reason, "Cancelled");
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

    /// <summary>Resolves a pending request exactly once.</summary>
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
