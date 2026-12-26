using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;

namespace PocketPilot.Channels.Slack;

/// <summary>
/// Routes Slack Socket Mode events and actions into the local runtime.
/// Uses outbound WebSocket and Web API connections without an inbound listener.
/// Approval actions resolve through the runtime's shared approval manager.
/// </summary>
public sealed class SlackChannelAdapter : IChannelAdapter
{
    private const string ChannelType = "slack";

    private sealed class ApprovalMessageRecord
    {
        /// <summary>
        /// Original approval text retained for the final decision update.
        /// </summary>
        public required string BaseText { get; init; }
        /// <summary>
        /// Slack timestamp identifying the message to update.
        /// </summary>
        public string? Ts { get; set; }
    }

    private readonly PocketPilotRuntime _runtime;
    private readonly SlackConfig _config;
    private readonly SlackWebClient _slack;
    private readonly ConcurrentDictionary<string, ApprovalMessageRecord> _approvalMessages = new();
    private readonly ConcurrentDictionary<string, bool> _originTurns = new();
    private CancellationTokenSource? _cts;
    private Task? _socketTask;
    private Task? _eventTask;
    /// <summary>
    /// Returns the channel key used by runtime configuration and session bindings.
    /// This value is the constant <c>slack</c>, independent of app settings.
    /// </summary>
    public string Name => ChannelType;
    /// <summary>
    /// Creates an adapter for the configured Slack app and allowed conversation.
    /// The runtime coordinates shared approvals and session resolution.
    /// </summary>
    public SlackChannelAdapter(PocketPilotRuntime runtime, SlackConfig config)
    {
        _runtime = runtime;
        _config = config;
        _slack = new SlackWebClient(config.BotToken, config.AppToken, config.ApiBase);
    }
    /// <summary>
    /// Starts the Socket Mode and event-processing loops under the supplied lifetime token.
    /// Returns after background tasks launch, before the socket necessarily connects.
    /// </summary>
    public Task StartAsync(CancellationToken ct)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _runtime.RegisterChannelName(Name);
        _eventTask = Task.Run(() => ConsumeRuntimeEventsAsync(_cts.Token), CancellationToken.None);
        _socketTask = Task.Run(() => SocketLoopAsync(_cts.Token), CancellationToken.None);
        Log.Info($"Slack Socket Mode adapter started (channel {_config.AllowedChannelId}).");
        return Task.CompletedTask;
    }
    /// <summary>
    /// Cancels the adapter loops and waits for them to finish.
    /// Calling stop before start or after a previous stop is safe.
    /// </summary>
    public async Task StopAsync(CancellationToken ct)
    {
        if (_cts is null) return;
        _cts.Cancel();
        if (_socketTask is not null)
        {
            try { await _socketTask.WaitAsync(TimeSpan.FromSeconds(3), ct); } catch { }
        }
        if (_eventTask is not null)
        {
            try { await _eventTask.WaitAsync(TimeSpan.FromSeconds(3), ct); } catch { }
        }
        _cts.Dispose();
        _cts = null;
    }
    /// <summary>
    /// Stops the loops and releases adapter-owned resources.
    /// Safe to call after an explicit stop.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None);
        _slack.Dispose();
    }

    private async Task SocketLoopAsync(CancellationToken ct)
    {
        int backoffMs = 1500;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                string socketUrl = await _slack.OpenSocketConnectionAsync(ct);
                await RunSocketSessionAsync(socketUrl, ct);
                backoffMs = 1500;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Info($"Slack Socket Mode disconnected: {ex.Message}. Reconnecting in {backoffMs / 1000.0:0.#}s...");
                try { await Task.Delay(backoffMs, ct); } catch (OperationCanceledException) { break; }
                backoffMs = Math.Min(backoffMs * 2, 30000);
            }
        }
    }

    private async Task RunSocketSessionAsync(string socketUrl, CancellationToken ct)
    {
        using ClientWebSocket ws = new();
        await ws.ConnectAsync(new Uri(socketUrl), ct);

        try
        {
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                string? raw = await ReceiveTextMessageAsync(ws, ct);
                if (raw is null) break;

                using JsonDocument doc = JsonDocument.Parse(raw);
                JsonElement root = doc.RootElement;

                string? envelopeId = root.TryGetProperty("envelope_id", out JsonElement envEl) && envEl.ValueKind == JsonValueKind.String
                    ? envEl.GetString()
                    : null;

                if (!string.IsNullOrEmpty(envelopeId))
                {
                    await SendAckAsync(ws, envelopeId, ct);
                }

                string? type = root.TryGetProperty("type", out JsonElement typeEl) ? typeEl.GetString() : null;
                if (type == "hello")
                {
                    Log.Info("Slack Socket Mode connected.");
                    continue;
                }
                if (type == "disconnect")
                {
                    Log.Info("Slack requested Socket Mode reconnect.");
                    return;
                }

                if (!root.TryGetProperty("payload", out JsonElement payload))
                    continue;

                if (type == "events_api")
                {
                    JsonElement cloned = payload.Clone();
                    _ = Task.Run(() => HandleEventsApiAsync(cloned, ct), CancellationToken.None);
                }
                else if (type == "interactive")
                {
                    JsonElement cloned = payload.Clone();
                    _ = Task.Run(() => HandleInteractiveAsync(cloned, ct), CancellationToken.None);
                }
            }
        }
        finally
        {
            if (ws.State == WebSocketState.Open)
            {
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "closing", CancellationToken.None); } catch { }
            }
        }
    }

    private static async Task SendAckAsync(ClientWebSocket ws, string envelopeId, CancellationToken ct)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { envelope_id = envelopeId }));
        await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
    }

    private static async Task<string?> ReceiveTextMessageAsync(ClientWebSocket ws, CancellationToken ct)
    {
        byte[] buffer = new byte[8192];
        using MemoryStream ms = new();
        while (true)
        {
            WebSocketReceiveResult result = await ws.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
                return Encoding.UTF8.GetString(ms.ToArray());
        }
    }

    private async Task HandleEventsApiAsync(JsonElement payload, CancellationToken ct)
    {
        try
        {
            if (!payload.TryGetProperty("event", out JsonElement ev)) return;
            string? eventType = ev.TryGetProperty("type", out JsonElement tEl) ? tEl.GetString() : null;
            if (eventType != "message") return;

            // Ignore bot messages, edits, and subtypes
            if (ev.TryGetProperty("bot_id", out _)) return;
            if (ev.TryGetProperty("subtype", out JsonElement subEl) && subEl.ValueKind == JsonValueKind.String) return;

            string? channelId = ev.TryGetProperty("channel", out JsonElement chEl) ? chEl.GetString() : null;
            if (!string.Equals(channelId, _config.AllowedChannelId, StringComparison.Ordinal)) return;

            string? userId = ev.TryGetProperty("user", out JsonElement uEl) ? uEl.GetString() : null;
            if (!string.Equals(userId, _config.AllowedUserId, StringComparison.Ordinal)) return;

            string text = ev.TryGetProperty("text", out JsonElement txtEl) ? (txtEl.GetString() ?? "").Trim() : "";
            if (string.IsNullOrEmpty(text)) return;

            if (text.StartsWith('!'))
            {
                await HandleCommandAsync(text, ct);
                return;
            }

            SessionDto? active = _runtime.Store.GetActiveChannelSession(ChannelType, _config.AllowedChannelId);
            if (active is null)
            {
                await _slack.PostMessageAsync(
                    _config.AllowedChannelId,
                    "No active session bound to Slack. Use `!new claude <path>` or `!use <shortId>`.",
                    ct: ct);
                return;
            }

            TurnDto turn = await _runtime.StartTurnAsync(new StartTurnRequest(active.Id, text), ct);
            _originTurns[turn.Id] = true;
        }
        catch (Exception ex)
        {
            await _slack.PostMessageAsync(_config.AllowedChannelId, $"Error: {ex.Message}", ct: ct);
        }
    }

    private async Task HandleInteractiveAsync(JsonElement payload, CancellationToken ct)
    {
        try
        {
            string? userId = payload.TryGetProperty("user", out JsonElement userEl) &&
                             userEl.TryGetProperty("id", out JsonElement uidEl)
                ? uidEl.GetString()
                : null;
            if (!string.Equals(userId, _config.AllowedUserId, StringComparison.Ordinal)) return;

            string? channelId = payload.TryGetProperty("channel", out JsonElement chEl) &&
                                chEl.TryGetProperty("id", out JsonElement cidEl)
                ? cidEl.GetString()
                : null;
            if (!string.Equals(channelId, _config.AllowedChannelId, StringComparison.Ordinal)) return;

            string? messageTs = payload.TryGetProperty("message", out JsonElement msgEl) &&
                                msgEl.TryGetProperty("ts", out JsonElement tsEl)
                ? tsEl.GetString()
                : null;

            if (!payload.TryGetProperty("actions", out JsonElement actions) || actions.ValueKind != JsonValueKind.Array)
                return;

            foreach (JsonElement action in actions.EnumerateArray())
            {
                string? actionId = action.TryGetProperty("action_id", out JsonElement aidEl) ? aidEl.GetString() : null;
                string? decisionId = action.TryGetProperty("value", out JsonElement valEl) ? valEl.GetString() : null;
                if (decisionId is null) continue;

                if (actionId == "pp_approve" || actionId == "pp_deny")
                {
                    bool allow = actionId == "pp_approve";
                    DecisionResolutionResult res = await _runtime.ResolveApprovalAsync(
                        decisionId,
                        allow ? ApprovalDecision.Allow : ApprovalDecision.Deny,
                        "Slack",
                        ct);

                    string baseText = _approvalMessages.TryGetValue(decisionId, out ApprovalMessageRecord? rec)
                        ? rec.BaseText
                        : $"Approval `{decisionId}`";
                    string badge = res.Status == DecisionResolutionStatus.Resolved
                        ? (allow ? "✅ Approved via Slack" : "❌ Denied via Slack")
                        : $"ℹ️ {res.Message ?? res.Status.ToString()}";

                    if (!string.IsNullOrEmpty(messageTs))
                    {
                        await _slack.UpdateMessageAsync(
                            _config.AllowedChannelId,
                            messageTs,
                            $"{baseText}\n\n*{badge}*",
                            ct: ct);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"Slack interactive error: {ex.Message}");
        }
    }

    private async Task HandleCommandAsync(string content, CancellationToken ct)
    {
        string[] parts = content.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        string cmd = parts[0].ToLowerInvariant();

        switch (cmd)
        {
            case "!help":
                await _slack.PostMessageAsync(_config.AllowedChannelId,
                    "*PocketPilot Slack Commands*\n" +
                    "`!new <claude|codex> <path>` — create and bind a session\n" +
                    "`!sessions` — list sessions\n" +
                    "`!use <shortId>` — switch active session\n" +
                    "`!status` — show runtime & away mode status\n" +
                    "`!stop` — stop active turn\n" +
                    "`!away [on|off]` — toggle Away Mode\n" +
                    "Send any plain message to prompt the active session.", ct: ct);
                break;

            case "!status":
            {
                RuntimeStatusDto status = await _runtime.GetStatusAsync(ct);
                SessionDto? active = _runtime.Store.GetActiveChannelSession(ChannelType, _config.AllowedChannelId);
                await _slack.PostMessageAsync(_config.AllowedChannelId,
                    $"*PocketPilot v{status.Version}* (PID {status.ProcessId})\n" +
                    $"Providers: `{string.Join(", ", status.Providers)}` | Channels: `{string.Join(", ", status.Channels)}`\n" +
                    $"Away Mode: `{(status.AwayModeEnabled ? "ON" : "OFF")}` | Active turns: `{status.ActiveTurnCount}` | Pending decisions: `{status.PendingDecisionCount}`\n" +
                    $"Active session: `{(active is null ? "(none)" : active.Label)}`", ct: ct);
                break;
            }

            case "!sessions":
            {
                IReadOnlyList<SessionDto> sessions = await _runtime.ListSessionsAsync(ct: ct);
                if (sessions.Count == 0)
                {
                    await _slack.PostMessageAsync(_config.AllowedChannelId, "No sessions yet. Use `!new claude <path>`.", ct: ct);
                    return;
                }
                string lines = string.Join('\n', sessions.Take(12).Select(s =>
                    $"• `#{s.ShortId}` [{s.Provider}] ({s.Status}) *{s.Title}* — `{s.Cwd}`"));
                await _slack.PostMessageAsync(_config.AllowedChannelId, lines, ct: ct);
                break;
            }

            case "!new":
            {
                if (parts.Length < 3)
                {
                    await _slack.PostMessageAsync(_config.AllowedChannelId, "Usage: `!new <claude|codex> <path>`", ct: ct);
                    return;
                }
                SessionDto created = await _runtime.CreateSessionAsync(new CreateSessionRequest(
                    parts[1].Trim().ToLowerInvariant(),
                    parts[2].Trim(),
                    ChannelType: ChannelType,
                    ChannelPeerId: _config.AllowedChannelId), ct);
                await _slack.PostMessageAsync(_config.AllowedChannelId,
                    $"Created and bound session *{created.Label}* (`{created.Cwd}`).", ct: ct);
                break;
            }

            case "!use":
            {
                if (parts.Length < 2)
                {
                    await _slack.PostMessageAsync(_config.AllowedChannelId, "Usage: `!use <shortId>`", ct: ct);
                    return;
                }
                string query = parts[1].Trim().TrimStart('#');
                IReadOnlyList<SessionDto> sessions = await _runtime.ListSessionsAsync(ct: ct);
                SessionDto? match = sessions.FirstOrDefault(s =>
                    s.ShortId.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                    s.Id.StartsWith(query, StringComparison.OrdinalIgnoreCase));
                if (match is null)
                {
                    await _slack.PostMessageAsync(_config.AllowedChannelId, $"Session `{query}` not found.", ct: ct);
                    return;
                }
                _runtime.Store.BindChannelSession(ChannelType, _config.AllowedChannelId, match.Id, setActive: true);
                await _slack.PostMessageAsync(_config.AllowedChannelId,
                    $"Switched Slack active session to *{match.Label}*.", ct: ct);
                break;
            }

            case "!stop":
            {
                SessionDto? active = _runtime.Store.GetActiveChannelSession(ChannelType, _config.AllowedChannelId);
                if (active is null)
                {
                    await _slack.PostMessageAsync(_config.AllowedChannelId, "No active session to stop.", ct: ct);
                    return;
                }
                await _runtime.StopTurnAsync(active.Id, ct);
                await _slack.PostMessageAsync(_config.AllowedChannelId, $"Stop requested for *{active.Label}*.", ct: ct);
                break;
            }

            case "!away":
            {
                if (parts.Length < 2)
                {
                    AwayModeStateDto current = await _runtime.GetAwayModeAsync(ct);
                    await _slack.PostMessageAsync(_config.AllowedChannelId,
                        $"Away Mode is currently *{(current.Enabled ? "ON" : "OFF")}* ({current.QueuedSummaryCount} queued summary items).", ct: ct);
                    return;
                }
                bool enable = parts[1].Equals("on", StringComparison.OrdinalIgnoreCase) ||
                              parts[1].Equals("true", StringComparison.OrdinalIgnoreCase) ||
                              parts[1] == "1";
                AwayModeStateDto updated = await _runtime.SetAwayModeAsync(enable, ct);
                await _slack.PostMessageAsync(_config.AllowedChannelId,
                    $"Away Mode set to *{(updated.Enabled ? "ON" : "OFF")}*.", ct: ct);
                break;
            }

            default:
                await _slack.PostMessageAsync(_config.AllowedChannelId, "Unknown command. Try `!help`.", ct: ct);
                break;
        }
    }

    private async Task ConsumeRuntimeEventsAsync(CancellationToken ct)
    {
        try
        {
            await foreach (RuntimeEvent ev in _runtime.SubscribeEventsAsync(ct: ct))
            {
                try
                {
                    bool isOrigin = ev.TurnId is not null && _originTurns.ContainsKey(ev.TurnId);
                    if (!_runtime.Notifications.ShouldNotifyRemote(ev, isOrigin))
                        continue;

                    await HandleRuntimeEventAsync(ev, ct);
                }
                catch (Exception ex)
                {
                    Log.Debug($"Slack event handler error: {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task HandleRuntimeEventAsync(RuntimeEvent ev, CancellationToken ct)
    {
        switch (ev)
        {
            case ApprovalRequestedEvent req:
            {
                string inputPreview = req.Decision.Payload.ValueKind == JsonValueKind.Undefined
                    ? ""
                    : req.Decision.Payload.GetRawText();
                if (inputPreview.Length > 600) inputPreview = inputPreview[..599] + "…";

                string text =
                    $"🔔 *Approval Requested* ({req.Decision.Source})\n" +
                    $"Tool: `{req.Decision.ToolName}` | Cwd: `{req.Decision.Cwd}`\n" +
                    (string.IsNullOrWhiteSpace(inputPreview) ? "" : $"```{inputPreview}```");

                string? ts = await _slack.PostMessageAsync(
                    _config.AllowedChannelId,
                    text,
                    SlackWebClient.BuildApprovalBlocks(text, req.Decision.Id),
                    ct);
                _approvalMessages[req.Decision.Id] = new ApprovalMessageRecord
                {
                    BaseText = text,
                    Ts = ts,
                };
                break;
            }

            case ApprovalResolvedEvent resolved:
            {
                if (_approvalMessages.TryRemove(resolved.DecisionId, out ApprovalMessageRecord? rec) &&
                    rec.Ts is not null &&
                    !resolved.ResolvedBy.Equals("Slack", StringComparison.OrdinalIgnoreCase))
                {
                    string badge = resolved.Decision == ApprovalDecision.Allow
                        ? $"✅ Approved via {resolved.ResolvedBy}"
                        : $"❌ Denied via {resolved.ResolvedBy}";
                    await _slack.UpdateMessageAsync(
                        _config.AllowedChannelId,
                        rec.Ts,
                        $"{rec.BaseText}\n\n*{badge}*",
                        ct: ct);
                }
                break;
            }

            case QuestionAskedEvent asked:
            {
                string summary = string.Join('\n', asked.Questions.Select((q, i) =>
                    $"{i + 1}. *{q.Header}*: {q.Question}" + (q.IsSecret ? " _(secret — answer in Desktop IDE)_" : "")));
                await _slack.PostMessageAsync(
                    _config.AllowedChannelId,
                    $"❓ *Question from {asked.Decision.Source}*\n{summary}\n_(Answer in Desktop IDE or Telegram)_",
                    ct: ct);
                break;
            }

            case TurnCompletedEvent { TurnId: { } turnId, SessionId: { } sessionId } completed:
            {
                _originTurns.TryRemove(turnId, out _);
                SessionDto? session = await _runtime.GetSessionAsync(sessionId, ct);
                string header = session is not null ? $"✅ *{session.Label}*\n" : "✅ *Turn Completed*\n";
                string body = string.IsNullOrWhiteSpace(completed.FinalText) ? "(no text output)" : completed.FinalText;
                await _slack.PostMessageAsync(_config.AllowedChannelId, header + body, ct: ct);
                break;
            }

            case TurnFailedEvent { TurnId: { } turnId, SessionId: { } sessionId } failed:
            {
                _originTurns.TryRemove(turnId, out _);
                SessionDto? session = await _runtime.GetSessionAsync(sessionId, ct);
                string header = session is not null ? $"⚠️ *{session.Label}*\n" : "⚠️ *Turn Failed*\n";
                await _slack.PostMessageAsync(_config.AllowedChannelId, header + failed.Reason, ct: ct);
                break;
            }
        }
    }
}
