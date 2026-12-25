using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;

namespace PocketPilot.Channels.Telegram;

/// <summary>
/// Optional Telegram channel adapter that connects to PocketPilotRuntime,
/// renders runtime events (streaming replies, activity, approvals, questions),
/// and forwards Telegram commands/callbacks into the runtime.
/// </summary>
public sealed class TelegramChannelAdapter : IChannelAdapter
{
    private const string ChannelType = "telegram";
    private const string ButtonNew = "🆕 New";
    private const string ButtonSessions = "📂 Sessions";
    private const string ButtonAttach = "🔗 Attach";
    private const string ButtonStatus = "📊 Status";
    private const string ButtonStop = "⏹ Stop";
    private const string ButtonPc = "💻 PC";
    private const string ButtonHelp = "❓ Help";

    private sealed record NewChoice(string Provider, string Path, DateTimeOffset CreatedAt);
    private sealed record TurnView(TelegramStreamer Streamer, ActivityFeed Activity);

    private sealed class ApprovalMessageState
    {
        /// <summary>
        /// Gets, sets, or exposes the init member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public required string BaseHtml { get; init; }
        /// <summary>
        /// Gets, sets, or exposes the set member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public long? MessageId { get; set; }
        /// <summary>
        /// Gets, sets, or exposes the set member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public string? PendingFinalHtml { get; set; }
    }

    private sealed class QuestionSelection
    {
        /// <summary>
        /// Gets, sets, or exposes the get member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public SortedSet<int> Options { get; } = new();
        /// <summary>
        /// Gets, sets, or exposes the set member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public string? Custom { get; set; }
        /// <summary>
        /// Gets, sets, or exposes the set member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public bool Skipped { get; set; }
        /// <summary>
        /// Gets, sets, or exposes the HasAnswer member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public bool HasAnswer => Options.Count > 0 || !string.IsNullOrWhiteSpace(Custom);
    }

    private sealed class QuestionMessageState
    {
        /// <summary>
        /// Gets, sets, or exposes the init member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public required string DecisionId { get; init; }
        /// <summary>
        /// Gets, sets, or exposes the init member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public required string HeaderHtml { get; init; }
        /// <summary>
        /// Gets, sets, or exposes the init member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public required IReadOnlyList<QuestionItemDto> Questions { get; init; }
        /// <summary>
        /// Gets, sets, or exposes the init member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public required QuestionSelection[] Selections { get; init; }
        /// <summary>
        /// Gets, sets, or exposes the set member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public long? MessageId { get; set; }
        /// <summary>
        /// Gets, sets, or exposes the set member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public int Index { get; set; }
        /// <summary>
        /// Gets, sets, or exposes the set member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public bool Resolved { get; set; }
        /// <summary>
        /// Gets, sets, or exposes the set member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public string? PendingFinalHtml { get; set; }
    }

    private sealed record TextWait(string DecisionId, int QuestionIndex);

    private readonly PocketPilotRuntime _runtime;
    private readonly TelegramConfig _tgConfig;
    private readonly TelegramClient _telegram;
    private readonly ConcurrentDictionary<string, TurnView> _turnViews = new();
    private readonly object _decisionLock = new();
    private readonly Dictionary<string, ApprovalMessageState> _approvalMessages = new();
    private readonly Dictionary<string, QuestionMessageState> _questionMessages = new();
    private TextWait? _textWait;
    private readonly object _choicesLock = new();
    private readonly Dictionary<string, NewChoice> _newChoices = new();
    private CancellationTokenSource? _cts;
    private Task? _pollTask;
    private Task? _eventTask;
    private long _offset;
    /// <summary>
    /// Gets, sets, or exposes the ChannelType member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public string Name => ChannelType;
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
    /// </summary>
    public TelegramChannelAdapter(PocketPilotRuntime runtime, TelegramConfig tgConfig)
    {
        _runtime = runtime;
        _tgConfig = tgConfig;
        _telegram = new TelegramClient(tgConfig.BotToken, tgConfig.ApiBase);
    }
    /// <summary>
    /// Performs the StartAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task StartAsync(CancellationToken ct)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _runtime.RegisterChannelName(Name);
        _eventTask = Task.Run(() => ConsumeEventsAsync(_cts.Token), CancellationToken.None);
        _pollTask = Task.Run(() => PollLoopAsync(_cts.Token), CancellationToken.None);
        return Task.CompletedTask;
    }
    /// <summary>
    /// Performs the StopAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task StopAsync(CancellationToken ct)
    {
        if (_cts is null) return;
        _cts.Cancel();
        if (_pollTask is not null)
        {
            try { await _pollTask.WaitAsync(TimeSpan.FromSeconds(3), ct); } catch { }
        }
        if (_eventTask is not null)
        {
            try { await _eventTask.WaitAsync(TimeSpan.FromSeconds(3), ct); } catch { }
        }
        _cts.Dispose();
        _cts = null;
    }
    /// <summary>
    /// Performs the DisposeAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None);
    }

    private async Task ConsumeEventsAsync(CancellationToken ct)
    {
        try
        {
            await foreach (RuntimeEvent ev in _runtime.SubscribeEventsAsync(ct: ct))
            {
                try
                {
                    await HandleRuntimeEventAsync(ev, ct);
                }
                catch (Exception ex)
                {
                    Log.Debug($"Telegram event handler failed for {ev.GetType().Name}: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task HandleRuntimeEventAsync(RuntimeEvent ev, CancellationToken ct)
    {
        string chatId = _tgConfig.AllowedChatId;

        switch (ev)
        {
            case TurnStartedEvent { TurnId: { } turnId } started:
            {
                TurnView view = new(new TelegramStreamer(_telegram, chatId), new ActivityFeed(_telegram, chatId));
                _turnViews[turnId] = view;
                if (started.Announced)
                    view.Streamer.Append($"Continuing from PC: {started.Prompt}\n\n");
                if (started.Attachment is not null)
                    view.Activity.Add($"🖼 image: {ShortName(started.Attachment.FileName, 60)} · {started.Attachment.SizeLabel}");
                break;
            }
            case TextDeltaEvent { TurnId: { } turnId } delta:
                if (_turnViews.TryGetValue(turnId, out TurnView? dv))
                    dv.Streamer.Append(delta.Delta);
                break;

            case ToolStartedEvent { TurnId: { } turnId } toolStart:
                if (_turnViews.TryGetValue(turnId, out TurnView? tsView))
                    tsView.Activity.Add(toolStart.Summary);
                break;

            case ToolOutputDeltaEvent { TurnId: { } turnId } outputDelta:
                if (_turnViews.TryGetValue(turnId, out TurnView? odView))
                    odView.Activity.SetLiveOutput(outputDelta.TailOutput);
                break;

            case ToolCompletedEvent { TurnId: { } turnId } toolDone:
                if (_turnViews.TryGetValue(turnId, out TurnView? tdView))
                {
                    tdView.Activity.ClearLiveOutput();
                    tdView.Activity.Add(toolDone.Summary);
                    if (!string.IsNullOrWhiteSpace(toolDone.OutputTail) &&
                        !toolDone.Summary.Contains("↳", StringComparison.Ordinal) &&
                        !toolDone.IsError)
                    {
                        tdView.Activity.Add("  ↳ " + toolDone.OutputTail);
                    }
                }
                break;

            case ActivityNoteEvent { TurnId: { } turnId } note:
                if (_turnViews.TryGetValue(turnId, out TurnView? noteView))
                    noteView.Activity.Add(note.Message);
                break;

            case TurnCompletedEvent { TurnId: { } turnId }:
                if (_turnViews.TryRemove(turnId, out TurnView? doneView))
                {
                    doneView.Activity.ClearLiveOutput();
                    await doneView.Activity.FinishAsync();
                    await doneView.Streamer.FinishAsync();
                }
                break;

            case TurnFailedEvent { TurnId: { } turnId } failed:
                if (_turnViews.TryRemove(turnId, out TurnView? failView))
                {
                    failView.Activity.ClearLiveOutput();
                    if (!failed.Interrupted && !string.IsNullOrWhiteSpace(failed.Reason))
                        failView.Streamer.Append($"\n\nError: {failed.Reason}");
                    await failView.Activity.FinishAsync();
                    await failView.Streamer.FinishAsync();
                }
                break;

            case ApprovalRequestedEvent req:
                await SendApprovalPromptAsync(req.Decision, ct);
                break;

            case ApprovalResolvedEvent resolved:
                await UpdateApprovalMessageAsync(resolved);
                break;

            case QuestionAskedEvent asked:
                await SendQuestionPromptAsync(asked, ct);
                break;

            case QuestionResolvedEvent qResolved:
                await UpdateQuestionMessageAsync(qResolved);
                break;
        }
    }

    private async Task SendApprovalPromptAsync(PendingDecisionDto decision, CancellationToken ct)
    {
        string baseHtml = ApprovalFormatter.BuildHtml(
            decision.Source, decision.Cwd, decision.ToolName, decision.Payload, decision.SessionLabel);
        ApprovalMessageState state = new() { BaseHtml = baseHtml };
        lock (_decisionLock) _approvalMessages[decision.Id] = state;

        object markup = new
        {
            inline_keyboard = new[]
            {
                new[]
                {
                    new { text = "Approve", callback_data = $"a:{decision.Id}" },
                    new { text = "Deny", callback_data = $"d:{decision.Id}" },
                },
            },
        };

        try
        {
            TelegramSentMessage sent = await _telegram.SendMessageAsync(_tgConfig.AllowedChatId, baseHtml, "HTML", markup, ct);
            string? pendingFinal;
            lock (_decisionLock)
            {
                state.MessageId = sent.MessageId;
                pendingFinal = state.PendingFinalHtml;
            }
            if (pendingFinal is not null)
                await _telegram.EditMessageTextAsync(_tgConfig.AllowedChatId, sent.MessageId, pendingFinal, "HTML", ct: ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Error($"Could not send approval {decision.Id} to Telegram: {ex.Message}");
        }
    }

    private async Task UpdateApprovalMessageAsync(ApprovalResolvedEvent resolved)
    {
        long? messageId;
        string finalHtml;
        lock (_decisionLock)
        {
            if (!_approvalMessages.TryGetValue(resolved.DecisionId, out ApprovalMessageState? state))
                return;
            string statusHtml = resolved.Decision == ApprovalDecision.Allow
                ? $"<b>Approved</b> ({WebUtility.HtmlEncode(resolved.ResolvedBy)})"
                : $"<b>{WebUtility.HtmlEncode(resolved.StatusText)}</b>";
            finalHtml = ApprovalFormatter.WithDecision(state.BaseHtml, statusHtml);
            messageId = state.MessageId;
            if (messageId is null)
            {
                state.PendingFinalHtml = finalHtml;
                return;
            }
            _approvalMessages.Remove(resolved.DecisionId);
        }

        try
        {
            await _telegram.EditMessageTextAsync(_tgConfig.AllowedChatId, messageId.Value, finalHtml, "HTML");
        }
        catch (Exception ex)
        {
            Log.Debug($"Could not edit approval message: {ex.Message}");
        }
    }

    private async Task SendQuestionPromptAsync(QuestionAskedEvent asked, CancellationToken ct)
    {
        if (asked.Decision.HasSecretFields)
        {
            await _telegram.SendMessageAsync(
                _tgConfig.AllowedChatId,
                "An agent asked for a secret value. Secret questions are not shown in Telegram for security; answer it locally in PocketPilot.",
                ct: ct);
            return;
        }

        if (asked.Questions.Count == 0 || asked.Questions.Any(q => q.Options.Count > 12))
            return;

        QuestionMessageState state = new()
        {
            DecisionId = asked.Decision.Id,
            HeaderHtml = QuestionFormatter.BuildHeader(asked.Decision.Source, asked.Decision.Cwd, asked.Decision.SessionLabel),
            Questions = asked.Questions,
            Selections = asked.Questions.Select(_ => new QuestionSelection()).ToArray(),
        };
        lock (_decisionLock) _questionMessages[asked.Decision.Id] = state;

        try
        {
            TelegramSentMessage sent = await _telegram.SendMessageAsync(
                _tgConfig.AllowedChatId,
                RenderCurrentQuestion(state),
                "HTML",
                BuildQuestionMarkup(state),
                ct);
            string? pendingFinal;
            lock (_decisionLock)
            {
                state.MessageId = sent.MessageId;
                pendingFinal = state.PendingFinalHtml;
            }
            if (pendingFinal is not null)
                await _telegram.EditMessageTextAsync(_tgConfig.AllowedChatId, sent.MessageId, pendingFinal, "HTML", ct: ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Error($"Could not send question {asked.Decision.Id} to Telegram: {ex.Message}");
        }
    }

    private async Task UpdateQuestionMessageAsync(QuestionResolvedEvent resolved)
    {
        long? messageId;
        string finalHtml;
        lock (_decisionLock)
        {
            if (!_questionMessages.TryGetValue(resolved.DecisionId, out QuestionMessageState? state))
                return;
            state.Resolved = true;
            if (_textWait?.DecisionId == resolved.DecisionId) _textWait = null;

            string statusHtml = resolved.Answers is { Count: > 0 }
                ? $"<b>Answered</b> ({WebUtility.HtmlEncode(resolved.ResolvedBy)})"
                : $"<b>{WebUtility.HtmlEncode(resolved.StatusText)}</b>";
            finalHtml = QuestionFormatter.RenderFinal(state.HeaderHtml, state.Questions, resolved.Answers, statusHtml);
            messageId = state.MessageId;
            if (messageId is null)
            {
                state.PendingFinalHtml = finalHtml;
                return;
            }
            _questionMessages.Remove(resolved.DecisionId);
        }

        try
        {
            await _telegram.EditMessageTextAsync(_tgConfig.AllowedChatId, messageId.Value, finalHtml, "HTML");
        }
        catch (Exception ex)
        {
            Log.Debug($"Could not edit question message: {ex.Message}");
        }
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        TimeSpan backoff = TimeSpan.FromSeconds(1);
        bool connected = false;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (!connected)
                {
                    TelegramUser me = await _telegram.GetMeAsync(ct);
                    await _telegram.DeleteWebhookAsync(ct);
                    Log.Info($"Connected to Telegram as @{me.Username}. Waiting for messages.");
                    connected = true;
                }

                IReadOnlyList<TelegramUpdate> updates = await _telegram.GetUpdatesAsync(_offset, 25, ct);
                backoff = TimeSpan.FromSeconds(1);
                foreach (TelegramUpdate update in updates)
                {
                    _offset = Math.Max(_offset, update.UpdateId + 1);
                    try
                    {
                        await HandleUpdateAsync(update, ct);
                    }
                    catch (Exception ex)
                    {
                        Log.Error($"Telegram update {update.UpdateId} failed: {ex.Message}");
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Error($"Telegram polling failed: {ex.Message}");
                try { await Task.Delay(backoff, ct); } catch (OperationCanceledException) { break; }
                backoff = TimeSpan.FromSeconds(Math.Min(30, backoff.TotalSeconds * 2));
            }
        }
    }

    private async Task HandleUpdateAsync(TelegramUpdate update, CancellationToken ct)
    {
        if (update.CallbackQuery is { } query)
        {
            await HandleCallbackAsync(query, ct);
            return;
        }
        if (update.Message is not null)
            await HandleMessageAsync(update.Message, ct);
    }

    private async Task HandleMessageAsync(TelegramMessage message, CancellationToken ct)
    {
        if (message.From is null) return;
        string chatId = message.Chat.Id.ToString();
        string userId = message.From.Id.ToString();
        if (chatId != _tgConfig.AllowedChatId || userId != _tgConfig.AllowedUserId)
        {
            Log.Debug($"Ignored message from chat {chatId} user {userId}");
            return;
        }

        (ImageSource? imageSource, string? imageError) = ImageInput.Describe(message);
        if (imageError is not null)
        {
            await _telegram.SendMessageAsync(chatId, imageError, ct: ct);
            return;
        }

        string? text = message.Text?.Trim();
        if (imageSource is not null)
        {
            string caption = message.Caption?.Trim() ?? "";
            await HandleImageMessageAsync(chatId, imageSource, caption, ct);
            return;
        }
        if (string.IsNullOrEmpty(text)) return;

        if (TryHandleQuestionTextInput(text)) return;
        if (await TryHandleMainButtonAsync(chatId, text, ct)) return;

        if (text.StartsWith('/'))
        {
            await HandleCommandAsync(chatId, text, ct);
            return;
        }

        SessionDto? active = _runtime.Store.GetActiveChannelSession(ChannelType, chatId);
        if (active is null)
        {
            await _telegram.SendMessageAsync(chatId,
                "No active session. Tap New to start one or Attach to resume a saved session.",
                replyMarkup: MainKeyboard(), ct: ct);
            return;
        }

        if (_runtime.IsSessionBusy(active.Id))
        {
            await _telegram.SendMessageAsync(chatId,
                "Still working on the previous message. Wait for it to finish or tap Stop.", ct: ct);
            return;
        }

        try
        {
            await _runtime.StartTurnAsync(new StartTurnRequest(active.Id, text, Announced: false), ct);
        }
        catch (Exception ex)
        {
            await _telegram.SendMessageAsync(chatId, $"Could not start turn: {ex.Message}", ct: ct);
        }
    }

    private async Task HandleImageMessageAsync(string chatId, ImageSource source, string caption, CancellationToken ct)
    {
        SessionDto? active = _runtime.Store.GetActiveChannelSession(ChannelType, chatId);
        if (active is null)
        {
            await _telegram.SendMessageAsync(chatId,
                "No active session. Tap New to start one or Attach to resume a saved session, then resend the image.",
                replyMarkup: MainKeyboard(), ct: ct);
            return;
        }

        if (_runtime.IsSessionBusy(active.Id))
        {
            await _telegram.SendMessageAsync(chatId,
                "Still working on the previous message. Wait for it to finish or tap Stop.", ct: ct);
            return;
        }

        AttachmentDto attachment;
        try
        {
            attachment = await ImageInput.DownloadAsync(_telegram, source, _runtime.Config.DataDir, ct);
        }
        catch (Exception ex)
        {
            Log.Error($"Image download failed: {ex.Message}");
            await _telegram.SendMessageAsync(chatId, $"Could not download the image: {ex.Message}", ct: ct);
            return;
        }

        string prompt = string.IsNullOrWhiteSpace(caption) ? ImageInput.DefaultPrompt : caption;
        try
        {
            await _runtime.StartTurnAsync(new StartTurnRequest(active.Id, prompt, Announced: false, attachment), ct);
        }
        catch (Exception ex)
        {
            await _telegram.SendMessageAsync(chatId, $"Could not start turn: {ex.Message}", ct: ct);
        }
    }

    private bool TryHandleQuestionTextInput(string text)
    {
        if (text.StartsWith('/')) return false;
        QuestionMessageState? state;
        int questionIndex;
        lock (_decisionLock)
        {
            if (_textWait is null) return false;
            TextWait wait = _textWait;
            _textWait = null;
            if (!_questionMessages.TryGetValue(wait.DecisionId, out state) || state.Resolved)
                return false;
            questionIndex = wait.QuestionIndex;
            QuestionSelection sel = state.Selections[questionIndex];
            sel.Options.Clear();
            sel.Custom = text;
            sel.Skipped = false;
        }

        _ = AdvanceQuestionAsync(state, questionIndex);
        return true;
    }

    private async Task<bool> TryHandleMainButtonAsync(string chatId, string text, CancellationToken ct)
    {
        switch (text)
        {
            case ButtonNew: await ShowNewEnginePickerAsync(chatId, ct); return true;
            case ButtonSessions: await ListSessionsAsync(chatId, ct); return true;
            case ButtonAttach: await ListAttachableAsync(chatId, ct); return true;
            case ButtonStatus: await StatusAsync(chatId, ct); return true;
            case ButtonStop: await StopAsync(chatId, "", ct); return true;
            case ButtonPc: await MoveToPcAsync(chatId, ct); return true;
            case ButtonHelp: await SendHelpAsync(chatId, ct); return true;
            default: return false;
        }
    }

    private async Task HandleCommandAsync(string chatId, string text, CancellationToken ct)
    {
        int space = text.IndexOf(' ');
        string command = (space < 0 ? text : text[..space]).Split('@')[0].ToLowerInvariant();
        string rest = space < 0 ? "" : text[(space + 1)..].Trim();

        switch (command)
        {
            case "/start":
            case "/help":
                await SendHelpAsync(chatId, ct);
                return;
            case "/menu":
                await _telegram.SendMessageAsync(chatId, "Menu is ready. Tap a button below.",
                    replyMarkup: MainKeyboard(), ct: ct);
                return;
            case "/new":
                await NewSessionAsync(chatId, rest, ct);
                return;
            case "/attach":
            case "/resume":
                await AttachAsync(chatId, rest, ct);
                return;
            case "/sessions":
                await ListSessionsAsync(chatId, ct);
                return;
            case "/use":
                await UseSessionAsync(chatId, rest, ct);
                return;
            case "/status":
                await StatusAsync(chatId, ct);
                return;
            case "/stop":
                await StopAsync(chatId, rest, ct);
                return;
            case "/pc":
            case "/desktop":
                await MoveToPcAsync(chatId, ct);
                return;
            default:
                await _telegram.SendMessageAsync(chatId, "Unknown command. Tap Help for the list.", ct: ct);
                return;
        }
    }

    private async Task HandleCallbackAsync(TelegramCallbackQuery query, CancellationToken ct)
    {
        if (query.From is null || query.Message is null) return;
        string chatId = query.Message.Chat.Id.ToString();
        string userId = query.From.Id.ToString();
        if (chatId != _tgConfig.AllowedChatId || userId != _tgConfig.AllowedUserId)
        {
            await _telegram.AnswerCallbackQueryAsync(query.Id, "Not allowed", ct);
            return;
        }

        string data = query.Data ?? "";
        long messageId = query.Message.MessageId;

        if (data.StartsWith("a:", StringComparison.Ordinal) || data.StartsWith("d:", StringComparison.Ordinal))
        {
            bool allow = data[0] == 'a';
            string id = data[2..];
            DecisionResolutionResult res = await _runtime.ResolveApprovalAsync(
                id, allow ? ApprovalDecision.Allow : ApprovalDecision.Deny, "Telegram", ct);
            string toast = res.Status == DecisionResolutionStatus.Resolved
                ? (allow ? "Approved" : "Denied")
                : "Already handled or expired";
            await _telegram.AnswerCallbackQueryAsync(query.Id, toast, ct);
            return;
        }

        if (data.StartsWith("q:", StringComparison.Ordinal) ||
            data.StartsWith("qd:", StringComparison.Ordinal) ||
            data.StartsWith("qs:", StringComparison.Ordinal) ||
            data.StartsWith("qt:", StringComparison.Ordinal))
        {
            await HandleQuestionCallbackAsync(query, data, ct);
            return;
        }

        if (data.StartsWith("new:", StringComparison.Ordinal))
        {
            string engine = data[4..];
            if (engine is not ("claude" or "codex"))
            {
                await _telegram.AnswerCallbackQueryAsync(query.Id, "Unknown engine", ct);
                return;
            }
            await _telegram.AnswerCallbackQueryAsync(query.Id, ct: ct);
            await ShowProjectPickerAsync(chatId, messageId, engine, ct);
            return;
        }

        if (data.StartsWith("newp:", StringComparison.Ordinal))
        {
            await _telegram.AnswerCallbackQueryAsync(query.Id, ct: ct);
            await HandleNewChoiceAsync(chatId, data[5..], messageId, ct);
            return;
        }

        if (data.StartsWith("att:", StringComparison.Ordinal))
        {
            string[] parts = data.Split(':', 3);
            if (parts.Length != 3)
            {
                await _telegram.AnswerCallbackQueryAsync(query.Id, "Bad attach action", ct);
                return;
            }
            await _telegram.AnswerCallbackQueryAsync(query.Id, "Attaching...", ct);
            await _telegram.EditMessageTextAsync(chatId, messageId, "Attaching...", ct: ct);
            await AttachByIdAsync(chatId, parts[1], parts[2], ct);
            return;
        }

        if (data.StartsWith("use:", StringComparison.Ordinal))
        {
            string? msg = SetActiveSession(chatId, data[4..]);
            await _telegram.AnswerCallbackQueryAsync(query.Id, msg is null ? "Not found" : "Switched", ct);
            if (msg is not null)
                await _telegram.EditMessageTextAsync(chatId, messageId, msg, ct: ct);
            return;
        }

        await _telegram.AnswerCallbackQueryAsync(query.Id, "Unknown action", ct);
    }

    private async Task HandleQuestionCallbackAsync(TelegramCallbackQuery query, string data, CancellationToken ct)
    {
        string[] parts = data.Split(':');
        if (parts.Length != 4 ||
            !int.TryParse(parts[2], out int questionIndex) ||
            !int.TryParse(parts[3], out int value))
        {
            await _telegram.AnswerCallbackQueryAsync(query.Id, "Unknown action", ct);
            return;
        }

        string action = parts[0];
        string id = parts[1];
        QuestionMessageState? state;
        lock (_decisionLock) _questionMessages.TryGetValue(id, out state);
        if (state is null || state.Resolved)
        {
            await _telegram.AnswerCallbackQueryAsync(query.Id, "Already handled or expired", ct);
            return;
        }
        if (questionIndex < 0 || questionIndex >= state.Questions.Count)
        {
            await _telegram.AnswerCallbackQueryAsync(query.Id, "Unknown action", ct);
            return;
        }

        QuestionItemDto question = state.Questions[questionIndex];
        QuestionSelection selection = state.Selections[questionIndex];

        if (action == "q")
        {
            if (value < 0 || value >= question.Options.Count)
            {
                await _telegram.AnswerCallbackQueryAsync(query.Id, "Unknown option", ct);
                return;
            }

            if (question.MultiSelect)
            {
                lock (_decisionLock)
                {
                    selection.Custom = null;
                    selection.Skipped = false;
                    if (!selection.Options.Add(value)) selection.Options.Remove(value);
                }
                await _telegram.AnswerCallbackQueryAsync(query.Id, ct: ct);
                await RefreshQuestionMessageAsync(state);
                return;
            }

            lock (_decisionLock)
            {
                selection.Custom = null;
                selection.Skipped = false;
                selection.Options.Clear();
                selection.Options.Add(value);
            }
            await _telegram.AnswerCallbackQueryAsync(query.Id, ct: ct);
            await AdvanceQuestionAsync(state, questionIndex);
            return;
        }

        if (action == "qd")
        {
            bool any;
            lock (_decisionLock) any = selection.HasAnswer;
            if (!any)
            {
                await _telegram.AnswerCallbackQueryAsync(query.Id, "Pick at least one option first", ct);
                return;
            }
            await _telegram.AnswerCallbackQueryAsync(query.Id, ct: ct);
            await AdvanceQuestionAsync(state, questionIndex);
            return;
        }

        if (action == "qs")
        {
            lock (_decisionLock)
            {
                selection.Custom = null;
                selection.Options.Clear();
                selection.Skipped = true;
            }
            await _telegram.AnswerCallbackQueryAsync(query.Id, "Skipped", ct);
            await AdvanceQuestionAsync(state, questionIndex);
            return;
        }

        if (action == "qt")
        {
            lock (_decisionLock) _textWait = new TextWait(id, questionIndex);
            await _telegram.AnswerCallbackQueryAsync(query.Id, "Type your answer in the chat", ct);
            return;
        }

        await _telegram.AnswerCallbackQueryAsync(query.Id, "Unknown action", ct);
    }

    private async Task AdvanceQuestionAsync(QuestionMessageState state, int answeredIndex)
    {
        int next = -1;
        lock (_decisionLock)
        {
            if (state.Resolved) return;
            int count = state.Questions.Count;
            for (int step = 1; step <= count; step++)
            {
                int candidate = (answeredIndex + step) % count;
                QuestionSelection sel = state.Selections[candidate];
                if (!sel.HasAnswer && !sel.Skipped)
                {
                    next = candidate;
                    break;
                }
            }
            if (next >= 0) state.Index = next;
        }

        if (next >= 0)
        {
            await RefreshQuestionMessageAsync(state);
            return;
        }

        List<QuestionAnswerDto> answers = new();
        lock (_decisionLock)
        {
            for (int i = 0; i < state.Questions.Count; i++)
            {
                QuestionItemDto q = state.Questions[i];
                QuestionSelection sel = state.Selections[i];
                if (!sel.HasAnswer) continue;
                string ans = !string.IsNullOrWhiteSpace(sel.Custom)
                    ? sel.Custom!
                    : string.Join(", ", sel.Options
                        .Where(x => x >= 0 && x < q.Options.Count)
                        .Select(x => q.Options[x].Label));
                if (ans.Length > 0) answers.Add(new QuestionAnswerDto(q.Question, ans));
            }
        }

        await _runtime.ResolveQuestionAsync(state.DecisionId, answers.Count == 0 ? null : answers, "Telegram");
    }

    private string RenderCurrentQuestion(QuestionMessageState state)
    {
        lock (_decisionLock)
        {
            return QuestionFormatter.RenderPrompt(
                state.HeaderHtml,
                state.Questions[state.Index],
                state.Index,
                state.Questions.Count,
                state.Selections[state.Index].Options);
        }
    }

    private object BuildQuestionMarkup(QuestionMessageState state)
    {
        List<List<object>> rows = new();
        lock (_decisionLock)
        {
            QuestionItemDto question = state.Questions[state.Index];
            QuestionSelection selection = state.Selections[state.Index];

            for (int i = 0; i < question.Options.Count; i++)
            {
                bool isPicked = question.MultiSelect && selection.Options.Contains(i);
                string label = (isPicked ? "✓ " : "") + TruncateButton(question.Options[i].Label);
                rows.Add(new List<object>
                {
                    new { text = label, callback_data = $"q:{state.DecisionId}:{state.Index}:{i}" },
                });
            }

            List<object> actions = new();
            if (question.MultiSelect)
                actions.Add(new { text = "Done", callback_data = $"qd:{state.DecisionId}:{state.Index}:0" });
            actions.Add(new { text = "Type answer", callback_data = $"qt:{state.DecisionId}:{state.Index}:0" });
            if (state.Questions.Count > 1)
                actions.Add(new { text = "Skip", callback_data = $"qs:{state.DecisionId}:{state.Index}:0" });
            rows.Add(actions);
        }
        return new { inline_keyboard = rows };
    }

    private async Task RefreshQuestionMessageAsync(QuestionMessageState state)
    {
        long? messageId;
        string html;
        object markup;
        lock (_decisionLock)
        {
            if (state.Resolved || state.MessageId is null) return;
            messageId = state.MessageId;
            html = RenderCurrentQuestion(state);
            markup = BuildQuestionMarkup(state);
        }

        try
        {
            await _telegram.EditMessageTextAsync(_tgConfig.AllowedChatId, messageId.Value, html, "HTML", markup);
        }
        catch (Exception ex)
        {
            Log.Debug($"Could not edit question message: {ex.Message}");
        }
    }

    private async Task SendHelpAsync(string chatId, CancellationToken ct)
        => await _telegram.SendMessageAsync(chatId, HelpText(), replyMarkup: MainKeyboard(), ct: ct);

    private async Task ShowNewEnginePickerAsync(string chatId, CancellationToken ct)
    {
        object markup = InlineKeyboard(new[]
        {
            new[] { ("Claude", "new:claude"), ("Codex", "new:codex") },
        });
        await _telegram.SendMessageAsync(chatId, "Which agent should the new session use?", replyMarkup: markup, ct: ct);
    }

    private async Task ShowProjectPickerAsync(string chatId, long messageId, string engine, CancellationToken ct)
    {
        IReadOnlyList<string> dirs = _runtime.Workspaces.DiscoverProjectDirectories(20);
        if (dirs.Count == 0)
        {
            await _telegram.EditMessageTextAsync(chatId, messageId,
                "No project folders were found under ALLOWED_ROOTS. Use /new <engine> <path> instead.", ct: ct);
            return;
        }

        List<(string Text, string Data)[]> rows = BuildProjectRows(engine, dirs);
        string text = $"Choose a project for {engine}:" +
            (dirs.Count >= 20 ? "\nShowing the first 20; use /new <engine> <path> for another." : "");
        await _telegram.EditMessageTextAsync(chatId, messageId, text, replyMarkup: InlineKeyboard(rows.ToArray()), ct: ct);
    }

    private async Task ShowProjectPickerForEngineAsync(string chatId, string engine, CancellationToken ct)
    {
        IReadOnlyList<string> dirs = _runtime.Workspaces.DiscoverProjectDirectories(20);
        if (dirs.Count == 0)
        {
            await _telegram.SendMessageAsync(chatId, $"Usage: /new {engine} <project-path>", ct: ct);
            return;
        }

        List<(string Text, string Data)[]> rows = BuildProjectRows(engine, dirs);
        await _telegram.SendMessageAsync(chatId, $"Choose a project for {engine}:",
            replyMarkup: InlineKeyboard(rows.ToArray()), ct: ct);
    }

    private List<(string Text, string Data)[]> BuildProjectRows(string engine, IReadOnlyList<string> dirs)
    {
        List<(string Text, string Data)[]> rows = new();
        lock (_choicesLock)
        {
            DateTimeOffset cutoff = DateTimeOffset.UtcNow.AddHours(-1);
            foreach (string key in _newChoices.Where(p => p.Value.CreatedAt < cutoff).Select(p => p.Key).ToList())
                _newChoices.Remove(key);

            foreach (string dir in dirs)
            {
                string token = NewChoiceToken();
                _newChoices[token] = new NewChoice(engine, dir, DateTimeOffset.UtcNow);
                rows.Add(new[] { ($"📁 {ShortName(Path.GetFileName(dir), 40)}", $"newp:{token}") });
            }
        }
        return rows;
    }

    private async Task NewSessionAsync(string chatId, string rest, CancellationToken ct)
    {
        string[] parts = rest.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 1)
        {
            await ShowNewEnginePickerAsync(chatId, ct);
            return;
        }

        string engine = parts[0].ToLowerInvariant();
        if (engine is not ("claude" or "codex"))
        {
            await _telegram.SendMessageAsync(chatId, "Engine must be claude or codex.", ct: ct);
            return;
        }
        if (parts.Length < 2)
        {
            await ShowProjectPickerForEngineAsync(chatId, engine, ct);
            return;
        }

        try
        {
            SessionDto session = await _runtime.CreateSessionAsync(
                new CreateSessionRequest(engine, parts[1], ChannelType: ChannelType, ChannelPeerId: chatId), ct);
            await _telegram.SendMessageAsync(chatId,
                $"Started {engine} session #{session.ShortId} in {session.Cwd}\nIt is now active. Send a message to begin.", ct: ct);
        }
        catch (Exception ex)
        {
            await _telegram.SendMessageAsync(chatId, ex.Message, ct: ct);
        }
    }

    private async Task HandleNewChoiceAsync(string chatId, string token, long messageId, CancellationToken ct)
    {
        NewChoice? choice;
        lock (_choicesLock)
        {
            if (_newChoices.TryGetValue(token, out choice))
                _newChoices.Remove(token);
        }

        if (choice is null)
        {
            await _telegram.EditMessageTextAsync(chatId, messageId, "That choice expired. Tap New to try again.", ct: ct);
            return;
        }

        await _telegram.EditMessageTextAsync(chatId, messageId, $"Starting {choice.Provider} in {choice.Path}...", ct: ct);
        SessionDto session = await _runtime.CreateSessionAsync(
            new CreateSessionRequest(choice.Provider, choice.Path, ChannelType: ChannelType, ChannelPeerId: chatId), ct);
        await _telegram.SendMessageAsync(chatId,
            $"Started {choice.Provider} session #{session.ShortId} in {choice.Path}\nIt is now active. Send a message to begin.", ct: ct);
    }

    private async Task AttachAsync(string chatId, string rest, CancellationToken ct)
    {
        string[] args = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (args.Length == 0)
        {
            await ListAttachableAsync(chatId, ct);
            return;
        }

        string? requestedProvider = null;
        string id;
        if (args.Length >= 2 && args[0] is "claude" or "codex")
        {
            requestedProvider = args[0];
            id = args[1];
        }
        else
        {
            id = args[0];
        }
        await AttachByIdAsync(chatId, requestedProvider, id.TrimStart('#'), ct);
    }

    private async Task AttachByIdAsync(string chatId, string? requestedProvider, string id, CancellationToken ct)
    {
        try
        {
            SessionDto session = await _runtime.AttachSessionAsync(
                new AttachSessionRequest(requestedProvider, id, ChannelType, chatId), ct);
            await _telegram.SendMessageAsync(chatId,
                $"Attached {session.Provider} session #{session.ShortId} in {session.Cwd}\n" +
                $"Saved conversation: {session.EngineSessionId}\n" +
                $"Topic: {session.Title}\n\n" +
                "It is now active. Send a message to continue it.", ct: ct);
        }
        catch (Exception ex)
        {
            await _telegram.SendMessageAsync(chatId, ex.Message, ct: ct);
        }
    }

    private async Task ListAttachableAsync(string chatId, CancellationToken ct)
    {
        IReadOnlyList<SavedSessionInfoDto> saved = await _runtime.ListSavedSessionsAsync(limit: 10, ct: ct);
        if (saved.Count == 0)
        {
            await _telegram.SendMessageAsync(chatId, "No saved sessions found under ALLOWED_ROOTS.", ct: ct);
            return;
        }

        List<(string Text, string Data)[]> rows = new();
        foreach (SavedSessionInfoDto s in saved)
        {
            string label = s.Provider == "claude" ? "Claude" : "Codex";
            rows.Add(new[] { ($"{label} · {ShortName(Path.GetFileName(s.Cwd), 18)} · {ShortName(s.Preview, 28)}", $"att:{s.Provider}:{s.EngineSessionId}") });
        }

        await _telegram.SendMessageAsync(chatId, "Recent saved sessions. Tap one to attach:",
            replyMarkup: InlineKeyboard(rows.ToArray()), ct: ct);
    }

    private async Task ListSessionsAsync(string chatId, CancellationToken ct)
    {
        IReadOnlyList<SessionDto> sessions = _runtime.Store.ListChannelSessions(ChannelType, chatId);
        if (sessions.Count == 0)
            sessions = await _runtime.ListSessionsAsync(ct: ct);

        if (sessions.Count == 0)
        {
            await _telegram.SendMessageAsync(chatId, "No sessions yet. Tap New to start one.",
                replyMarkup: MainKeyboard(), ct: ct);
            return;
        }

        SessionDto? active = _runtime.Store.GetActiveChannelSession(ChannelType, chatId);
        List<(string Text, string Data)[]> rows = new();
        foreach (SessionDto s in sessions.Take(15))
        {
            string activeMark = active is not null && s.Id == active.Id ? "✓ " : "";
            string busy = _runtime.IsSessionBusy(s.Id) ? " · working" : "";
            rows.Add(new[] { ($"{activeMark}#{s.ShortId} {s.Provider} · {ShortName(s.Title, 30)}{busy}", $"use:{s.ShortId}") });
        }

        await _telegram.SendMessageAsync(chatId, "Sessions. Tap one to make it active:",
            replyMarkup: InlineKeyboard(rows.ToArray()), ct: ct);
    }

    private async Task UseSessionAsync(string chatId, string rest, CancellationToken ct)
    {
        string? message = SetActiveSession(chatId, rest.Trim().TrimStart('#'));
        await _telegram.SendMessageAsync(chatId, message ?? "No session with that id.", ct: ct);
    }

    private string? SetActiveSession(string chatId, string id)
    {
        SessionDto? match = _runtime.Store.GetSession(id);
        if (match is null) return null;
        _runtime.Store.BindChannelSession(ChannelType, chatId, match.Id, setActive: true);
        return $"Active session is now #{match.ShortId} ({match.Provider}, {match.Cwd}).";
    }

    private async Task StatusAsync(string chatId, CancellationToken ct)
    {
        SessionDto? active = _runtime.Store.GetActiveChannelSession(ChannelType, chatId);
        if (active is null)
        {
            await _telegram.SendMessageAsync(chatId, "No active session.", replyMarkup: MainKeyboard(), ct: ct);
            return;
        }

        string[] lines =
        {
            $"Session #{active.ShortId}",
            $"Engine: {active.Provider}",
            $"Project: {active.Cwd}",
            $"State: {(_runtime.IsSessionBusy(active.Id) ? "working" : "idle")}",
            $"Engine session: {active.EngineSessionId ?? "(not started)"}",
        };
        await _telegram.SendMessageAsync(chatId, string.Join('\n', lines), ct: ct);
    }

    private async Task StopAsync(string chatId, string rest, CancellationToken ct)
    {
        string clean = rest.Trim().TrimStart('#');
        SessionDto? session = clean.Length == 0
            ? _runtime.Store.GetActiveChannelSession(ChannelType, chatId)
            : _runtime.Store.GetSession(clean);
        if (session is null)
        {
            await _telegram.SendMessageAsync(chatId, "No active session.", ct: ct);
            return;
        }
        if (!_runtime.IsSessionBusy(session.Id))
        {
            await _telegram.SendMessageAsync(chatId, "Nothing is running.", ct: ct);
            return;
        }

        try
        {
            await _runtime.StopTurnAsync(session.Id, ct);
            await _telegram.SendMessageAsync(chatId, "Stopping...", ct: ct);
        }
        catch (Exception ex)
        {
            await _telegram.SendMessageAsync(chatId, $"Could not stop: {ex.Message}", ct: ct);
        }
    }

    private async Task MoveToPcAsync(string chatId, CancellationToken ct)
    {
        SessionDto? active = _runtime.Store.GetActiveChannelSession(ChannelType, chatId);
        if (active is null)
        {
            await _telegram.SendMessageAsync(chatId, "No active session.", ct: ct);
            return;
        }

        (_, string message) = await _runtime.MoveSessionToPcAsync(active.Id, ChannelType, chatId, ct);
        await _telegram.SendMessageAsync(chatId, message, ct: ct);
    }

    private static string NewChoiceToken()
    {
        Span<byte> bytes = stackalloc byte[4];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static string ShortName(string text, int max)
        => text.Length <= max ? text : text[..max] + "...";

    private static string TruncateButton(string label)
        => label.Length <= 48 ? label : label[..47] + "…";

    private static object InlineKeyboard(params (string Text, string Data)[][] rows)
        => new
        {
            inline_keyboard = rows
                .Select(r => r.Select(b => new { text = b.Text, callback_data = b.Data }).ToArray())
                .ToArray(),
        };

    private static object MainKeyboard()
        => new
        {
            keyboard = new[]
            {
                new[] { new { text = ButtonNew }, new { text = ButtonSessions } },
                new[] { new { text = ButtonAttach }, new { text = ButtonStatus } },
                new[] { new { text = ButtonStop }, new { text = ButtonPc } },
                new[] { new { text = ButtonHelp } },
            },
            resize_keyboard = true,
            is_persistent = true,
        };

    private static string HelpText() =>
        "Tap a button below, or send plain text to give the active session its next instruction.\n\n" +
        "Buttons:\n" +
        "New - start a Claude or Codex session\n" +
        "Sessions - switch between sessions\n" +
        "Attach - resume a saved conversation\n" +
        "Status - show the active session\n" +
        "Stop - stop the current turn\n" +
        "PC - move the active session to a terminal on the PC\n\n" +
        "Commands also work: /new, /attach, /sessions, /use, /status, /stop, /pc, /menu.\n\n" +
        "Moving between devices:\n" +
        "/pc - stop the active session here and open it in a terminal on the PC\n" +
        "Inside a PC Claude Code session, run /to-telegram to hand it back to PocketPilot.\n" +
        "For a Codex session on the PC, run: PocketPilot.exe handoff --codex --session <thread-id>\n\n" +
        "When a tool needs permission, a message with Approve / Deny buttons appears here. " +
        "If you do not answer before the timeout, the request is denied.";
}
