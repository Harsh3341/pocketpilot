using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;

namespace PocketPilot.Channels.Discord;

/// <summary>
/// Routes Discord Gateway events and REST interactions into the local runtime.
/// Connects outbound without exposing an inbound listener or webhook.
/// Approval controls resolve through the runtime's shared approval manager.
/// </summary>
public sealed class DiscordChannelAdapter : IChannelAdapter
{
    private const string ChannelType = "discord";
    // Intents: GUILDS (1<<0) | GUILD_MESSAGES (1<<9) | DIRECT_MESSAGES (1<<12) | MESSAGE_CONTENT (1<<15)
    private const int GatewayIntents = (1 << 0) | (1 << 9) | (1 << 12) | (1 << 15);

    private sealed class ApprovalMessageRecord
    {
        /// <summary>
        /// Original approval text retained for the final decision edit.
        /// </summary>
        public required string BaseText { get; init; }
        /// <summary>
        /// Discord message identifier assigned after the initial send succeeds.
        /// </summary>
        public string? MessageId { get; set; }
    }

    private readonly PocketPilotRuntime _runtime;
    private readonly DiscordConfig _config;
    private readonly DiscordRestClient _rest;
    private readonly ConcurrentDictionary<string, ApprovalMessageRecord> _approvalMessages = new();
    private readonly ConcurrentDictionary<string, bool> _originTurns = new();
    private CancellationTokenSource? _cts;
    private Task? _gatewayTask;
    private Task? _eventTask;
    private long? _lastSequence;
    /// <summary>
    /// Returns the channel key used by runtime configuration and session bindings.
    /// This value is the constant <c>discord</c>, independent of bot settings.
    /// </summary>
    public string Name => ChannelType;
    /// <summary>
    /// Creates an adapter for the configured Discord bot and allowed channel.
    /// The runtime coordinates shared approvals and session resolution.
    /// </summary>
    public DiscordChannelAdapter(PocketPilotRuntime runtime, DiscordConfig config)
    {
        _runtime = runtime;
        _config = config;
        _rest = new DiscordRestClient(config.BotToken, config.ApiBase);
    }
    /// <summary>
    /// Starts the gateway and event-processing loops under the supplied lifetime token.
    /// Returns after the background tasks launch, before the gateway necessarily connects.
    /// </summary>
    public Task StartAsync(CancellationToken ct)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _runtime.RegisterChannelName(Name);
        _eventTask = Task.Run(() => ConsumeRuntimeEventsAsync(_cts.Token), CancellationToken.None);
        _gatewayTask = Task.Run(() => GatewayLoopAsync(_cts.Token), CancellationToken.None);
        Log.Info($"Discord channel adapter started (channel {_config.AllowedChannelId}).");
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
        if (_gatewayTask is not null)
        {
            try { await _gatewayTask.WaitAsync(TimeSpan.FromSeconds(3), ct); } catch { }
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
        _rest.Dispose();
    }

    private async Task GatewayLoopAsync(CancellationToken ct)
    {
        int backoffMs = 1500;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RunGatewaySessionAsync(ct);
                backoffMs = 1500;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Info($"Discord Gateway disconnected: {ex.Message}. Reconnecting in {backoffMs / 1000.0:0.#}s...");
                try { await Task.Delay(backoffMs, ct); } catch (OperationCanceledException) { break; }
                backoffMs = Math.Min(backoffMs * 2, 30000);
            }
        }
    }

    private async Task RunGatewaySessionAsync(CancellationToken ct)
    {
        using ClientWebSocket ws = new();
        await ws.ConnectAsync(new Uri(_config.GatewayUrl), ct);

        using CancellationTokenSource sessionCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task? heartbeatTask = null;

        try
        {
            while (ws.State == WebSocketState.Open && !sessionCts.IsCancellationRequested)
            {
                string? raw = await ReceiveTextMessageAsync(ws, sessionCts.Token);
                if (raw is null) break;

                using JsonDocument doc = JsonDocument.Parse(raw);
                JsonElement root = doc.RootElement;

                if (root.TryGetProperty("s", out JsonElement seqEl) && seqEl.ValueKind == JsonValueKind.Number)
                    _lastSequence = seqEl.GetInt64();

                int op = root.TryGetProperty("op", out JsonElement opEl) ? opEl.GetInt32() : -1;
                string? eventType = root.TryGetProperty("t", out JsonElement tEl) && tEl.ValueKind == JsonValueKind.String
                    ? tEl.GetString()
                    : null;
                JsonElement data = root.TryGetProperty("d", out JsonElement dEl) ? dEl : default;

                switch (op)
                {
                    case 10: // HELLO
                    {
                        int intervalMs = data.TryGetProperty("heartbeat_interval", out JsonElement hbEl)
                            ? hbEl.GetInt32()
                            : 41250;
                        heartbeatTask ??= Task.Run(() => HeartbeatLoopAsync(ws, intervalMs, sessionCts.Token), CancellationToken.None);
                        await SendIdentifyAsync(ws, sessionCts.Token);
                        break;
                    }
                    case 1: // HEARTBEAT REQUEST
                        await SendHeartbeatAsync(ws, sessionCts.Token);
                        break;
                    case 7: // RECONNECT
                    case 9: // INVALID SESSION
                        return;
                    case 0: // DISPATCH
                        if (eventType == "READY")
                        {
                            string botName = data.TryGetProperty("user", out JsonElement u) && u.TryGetProperty("username", out JsonElement un)
                                ? un.GetString() ?? "bot"
                                : "bot";
                            Log.Info($"Discord Gateway connected as {botName}.");
                        }
                        else if (eventType == "MESSAGE_CREATE")
                        {
                            JsonElement cloned = data.Clone();
                            _ = Task.Run(() => HandleMessageCreateAsync(cloned, ct), CancellationToken.None);
                        }
                        else if (eventType == "INTERACTION_CREATE")
                        {
                            JsonElement cloned = data.Clone();
                            _ = Task.Run(() => HandleInteractionCreateAsync(cloned, ct), CancellationToken.None);
                        }
                        break;
                }
            }
        }
        finally
        {
            sessionCts.Cancel();
            if (heartbeatTask is not null)
            {
                try { await heartbeatTask.WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None); } catch { }
            }
            if (ws.State == WebSocketState.Open)
            {
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "closing", CancellationToken.None); } catch { }
            }
        }
    }

    private async Task HeartbeatLoopAsync(ClientWebSocket ws, int intervalMs, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
        {
            await Task.Delay(intervalMs, ct);
            await SendHeartbeatAsync(ws, ct);
        }
    }

    private Task SendHeartbeatAsync(ClientWebSocket ws, CancellationToken ct)
        => SendGatewayJsonAsync(ws, new { op = 1, d = _lastSequence }, ct);

    private Task SendIdentifyAsync(ClientWebSocket ws, CancellationToken ct)
        => SendGatewayJsonAsync(ws, new
        {
            op = 2,
            d = new
            {
                token = _config.BotToken,
                intents = GatewayIntents,
                properties = new
                {
                    os = Environment.OSVersion.Platform.ToString(),
                    browser = "PocketPilot",
                    device = "PocketPilot",
                },
            },
        }, ct);

    private static async Task SendGatewayJsonAsync(ClientWebSocket ws, object payload, CancellationToken ct)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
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

    private async Task HandleMessageCreateAsync(JsonElement msg, CancellationToken ct)
    {
        try
        {
            string? channelId = msg.TryGetProperty("channel_id", out JsonElement chEl) ? chEl.GetString() : null;
            if (!string.Equals(channelId, _config.AllowedChannelId, StringComparison.Ordinal)) return;

            if (!msg.TryGetProperty("author", out JsonElement author)) return;
            if (author.TryGetProperty("bot", out JsonElement botEl) && botEl.ValueKind == JsonValueKind.True) return;

            string? userId = author.TryGetProperty("id", out JsonElement uidEl) ? uidEl.GetString() : null;
            if (!string.Equals(userId, _config.AllowedUserId, StringComparison.Ordinal)) return;

            string content = msg.TryGetProperty("content", out JsonElement cEl) ? (cEl.GetString() ?? "").Trim() : "";
            if (string.IsNullOrEmpty(content)) return;

            if (content.StartsWith('!'))
            {
                await HandleCommandAsync(content, ct);
                return;
            }

            SessionDto? active = _runtime.Store.GetActiveChannelSession(ChannelType, _config.AllowedChannelId);
            if (active is null)
            {
                await _rest.SendMessageAsync(
                    _config.AllowedChannelId,
                    "No active session bound to Discord. Use `!new claude <path>` or `!use <shortId>`.",
                    ct: ct);
                return;
            }

            TurnDto turn = await _runtime.StartTurnAsync(new StartTurnRequest(active.Id, content), ct);
            _originTurns[turn.Id] = true;
        }
        catch (Exception ex)
        {
            await _rest.SendMessageAsync(_config.AllowedChannelId, $"Error: {ex.Message}", ct: ct);
        }
    }

    private async Task HandleInteractionCreateAsync(JsonElement interaction, CancellationToken ct)
    {
        try
        {
            string? channelId = interaction.TryGetProperty("channel_id", out JsonElement chEl) ? chEl.GetString() : null;
            if (!string.Equals(channelId, _config.AllowedChannelId, StringComparison.Ordinal)) return;

            string? userId = null;
            if (interaction.TryGetProperty("member", out JsonElement member) &&
                member.TryGetProperty("user", out JsonElement mu) &&
                mu.TryGetProperty("id", out JsonElement muid))
                userId = muid.GetString();
            else if (interaction.TryGetProperty("user", out JsonElement du) &&
                     du.TryGetProperty("id", out JsonElement duid))
                userId = duid.GetString();

            if (!string.Equals(userId, _config.AllowedUserId, StringComparison.Ordinal)) return;

            string? interactionId = interaction.TryGetProperty("id", out JsonElement idEl) ? idEl.GetString() : null;
            string? token = interaction.TryGetProperty("token", out JsonElement tokEl) ? tokEl.GetString() : null;
            string? customId = interaction.TryGetProperty("data", out JsonElement dataEl) &&
                               dataEl.TryGetProperty("custom_id", out JsonElement cidEl)
                ? cidEl.GetString()
                : null;

            if (interactionId is null || token is null || customId is null) return;

            if (customId.StartsWith("pp:allow:", StringComparison.Ordinal) ||
                customId.StartsWith("pp:deny:", StringComparison.Ordinal))
            {
                bool allow = customId.StartsWith("pp:allow:", StringComparison.Ordinal);
                string decisionId = customId[(allow ? "pp:allow:".Length : "pp:deny:".Length)..];
                DecisionResolutionResult res = await _runtime.ResolveApprovalAsync(
                    decisionId,
                    allow ? ApprovalDecision.Allow : ApprovalDecision.Deny,
                    "Discord",
                    ct);

                string baseText = _approvalMessages.TryGetValue(decisionId, out ApprovalMessageRecord? rec)
                    ? rec.BaseText
                    : $"Approval `{decisionId}`";
                string badge = res.Status == DecisionResolutionStatus.Resolved
                    ? (allow ? "✅ Approved via Discord" : "❌ Denied via Discord")
                    : $"ℹ️ {res.Message ?? res.Status.ToString()}";

                await _rest.RespondInteractionUpdateAsync(interactionId, token, $"{baseText}\n\n**{badge}**", ct);
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"Discord interaction error: {ex.Message}");
        }
    }

    private async Task HandleCommandAsync(string content, CancellationToken ct)
    {
        string[] parts = content.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        string cmd = parts[0].ToLowerInvariant();

        switch (cmd)
        {
            case "!help":
                await _rest.SendMessageAsync(_config.AllowedChannelId,
                    "**PocketPilot Discord Commands**\n" +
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
                await _rest.SendMessageAsync(_config.AllowedChannelId,
                    $"**PocketPilot v{status.Version}** (PID {status.ProcessId})\n" +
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
                    await _rest.SendMessageAsync(_config.AllowedChannelId, "No sessions yet. Use `!new claude <path>`.", ct: ct);
                    return;
                }
                string lines = string.Join('\n', sessions.Take(12).Select(s =>
                    $"• `#{s.ShortId}` [{s.Provider}] ({s.Status}) **{s.Title}** — `{s.Cwd}`"));
                await _rest.SendMessageAsync(_config.AllowedChannelId, lines, ct: ct);
                break;
            }

            case "!new":
            {
                if (parts.Length < 3)
                {
                    await _rest.SendMessageAsync(_config.AllowedChannelId, "Usage: `!new <claude|codex> <path>`", ct: ct);
                    return;
                }
                SessionDto created = await _runtime.CreateSessionAsync(new CreateSessionRequest(
                    parts[1].Trim().ToLowerInvariant(),
                    parts[2].Trim(),
                    ChannelType: ChannelType,
                    ChannelPeerId: _config.AllowedChannelId), ct);
                await _rest.SendMessageAsync(_config.AllowedChannelId,
                    $"Created and bound session **{created.Label}** (`{created.Cwd}`).", ct: ct);
                break;
            }

            case "!use":
            {
                if (parts.Length < 2)
                {
                    await _rest.SendMessageAsync(_config.AllowedChannelId, "Usage: `!use <shortId>`", ct: ct);
                    return;
                }
                string query = parts[1].Trim().TrimStart('#');
                IReadOnlyList<SessionDto> sessions = await _runtime.ListSessionsAsync(ct: ct);
                SessionDto? match = sessions.FirstOrDefault(s =>
                    s.ShortId.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                    s.Id.StartsWith(query, StringComparison.OrdinalIgnoreCase));
                if (match is null)
                {
                    await _rest.SendMessageAsync(_config.AllowedChannelId, $"Session `{query}` not found.", ct: ct);
                    return;
                }
                _runtime.Store.BindChannelSession(ChannelType, _config.AllowedChannelId, match.Id, setActive: true);
                await _rest.SendMessageAsync(_config.AllowedChannelId,
                    $"Switched Discord active session to **{match.Label}**.", ct: ct);
                break;
            }

            case "!stop":
            {
                SessionDto? active = _runtime.Store.GetActiveChannelSession(ChannelType, _config.AllowedChannelId);
                if (active is null)
                {
                    await _rest.SendMessageAsync(_config.AllowedChannelId, "No active session to stop.", ct: ct);
                    return;
                }
                await _runtime.StopTurnAsync(active.Id, ct);
                await _rest.SendMessageAsync(_config.AllowedChannelId, $"Stop requested for **{active.Label}**.", ct: ct);
                break;
            }

            case "!away":
            {
                if (parts.Length < 2)
                {
                    AwayModeStateDto current = await _runtime.GetAwayModeAsync(ct);
                    await _rest.SendMessageAsync(_config.AllowedChannelId,
                        $"Away Mode is currently **{(current.Enabled ? "ON" : "OFF")}** ({current.QueuedSummaryCount} queued summary items).", ct: ct);
                    return;
                }
                bool enable = parts[1].Equals("on", StringComparison.OrdinalIgnoreCase) ||
                              parts[1].Equals("true", StringComparison.OrdinalIgnoreCase) ||
                              parts[1] == "1";
                AwayModeStateDto updated = await _runtime.SetAwayModeAsync(enable, ct);
                await _rest.SendMessageAsync(_config.AllowedChannelId,
                    $"Away Mode set to **{(updated.Enabled ? "ON" : "OFF")}**.", ct: ct);
                break;
            }

            default:
                await _rest.SendMessageAsync(_config.AllowedChannelId, "Unknown command. Try `!help`.", ct: ct);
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
                    Log.Debug($"Discord event handler error: {ex.Message}");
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
                    $"🔔 **Approval Requested** ({req.Decision.Source})\n" +
                    $"Tool: `{req.Decision.ToolName}` | Cwd: `{req.Decision.Cwd}`\n" +
                    (string.IsNullOrWhiteSpace(inputPreview) ? "" : $"```json\n{inputPreview}\n```");

                string? messageId = await _rest.SendMessageAsync(
                    _config.AllowedChannelId,
                    text,
                    DiscordRestClient.BuildApprovalButtons(req.Decision.Id),
                    ct);
                _approvalMessages[req.Decision.Id] = new ApprovalMessageRecord
                {
                    BaseText = text,
                    MessageId = messageId,
                };
                break;
            }

            case ApprovalResolvedEvent resolved:
            {
                if (_approvalMessages.TryRemove(resolved.DecisionId, out ApprovalMessageRecord? rec) &&
                    rec.MessageId is not null &&
                    !resolved.ResolvedBy.Equals("Discord", StringComparison.OrdinalIgnoreCase))
                {
                    string badge = resolved.Decision == ApprovalDecision.Allow
                        ? $"✅ Approved via {resolved.ResolvedBy}"
                        : $"❌ Denied via {resolved.ResolvedBy}";
                    await _rest.EditMessageAsync(
                        _config.AllowedChannelId,
                        rec.MessageId,
                        $"{rec.BaseText}\n\n**{badge}**",
                        ct: ct);
                }
                break;
            }

            case QuestionAskedEvent asked:
            {
                string summary = string.Join('\n', asked.Questions.Select((q, i) =>
                    $"{i + 1}. **{q.Header}**: {q.Question}" + (q.IsSecret ? " *(secret — answer in Desktop IDE)*" : "")));
                await _rest.SendMessageAsync(
                    _config.AllowedChannelId,
                    $"❓ **Question from {asked.Decision.Source}**\n{summary}\n*(Answer in Desktop IDE or Telegram)*",
                    ct: ct);
                break;
            }

            case TurnCompletedEvent { TurnId: { } turnId, SessionId: { } sessionId } completed:
            {
                _originTurns.TryRemove(turnId, out _);
                SessionDto? session = await _runtime.GetSessionAsync(sessionId, ct);
                string header = session is not null ? $"✅ **{session.Label}**\n" : "✅ **Turn Completed**\n";
                string body = string.IsNullOrWhiteSpace(completed.FinalText) ? "(no text output)" : completed.FinalText;
                await _rest.SendMessageAsync(_config.AllowedChannelId, header + body, ct: ct);
                break;
            }

            case TurnFailedEvent { TurnId: { } turnId, SessionId: { } sessionId } failed:
            {
                _originTurns.TryRemove(turnId, out _);
                SessionDto? session = await _runtime.GetSessionAsync(sessionId, ct);
                string header = session is not null ? $"⚠️ **{session.Label}**\n" : "⚠️ **Turn Failed**\n";
                await _rest.SendMessageAsync(_config.AllowedChannelId, header + failed.Reason, ct: ct);
                break;
            }
        }
    }
}
