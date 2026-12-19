using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PocketPilot.Approvals;
using PocketPilot.Telegram;

namespace PocketPilot.Codex;

/// <summary>Metadata for one saved Codex thread.</summary>
public sealed record CodexThreadInfo(
    string Id, string Cwd, string Title, DateTimeOffset UpdatedAt);

/// <summary>Drives Codex through its app-server JSON-RPC interface.</summary>
public sealed class CodexEngine(AppConfig config, ApprovalBroker broker) : IAsyncDisposable
{
    private sealed record ActiveTurn(SessionRuntime Session, TelegramStreamer Streamer, Telegram.ActivityFeed Activity);

    private readonly SemaphoreSlim _rpcLock = new(1, 1);
    private readonly ConcurrentDictionary<string, ActiveTurn> _active = new();
    private readonly ConcurrentDictionary<string, JsonElement> _items = new();
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _deltaItems = new();
    private readonly ConcurrentDictionary<string, System.Text.StringBuilder> _commandOutputs = new();
    private CodexRpcClient? _rpc;

    /// <summary>Starts a Codex turn for one prompt.</summary>
    public async Task SendAsync(
        SessionRuntime session, string text, TelegramStreamer streamer, Telegram.ActivityFeed activity,
        ImageAttachment? image = null, CancellationToken ct = default)
    {
        CodexRpcClient rpc = await EnsureRpcAsync(ct);
        string threadId = await EnsureThreadAsync(session, rpc, ct);
        _active[threadId] = new ActiveTurn(session, streamer, activity);

        try
        {
            List<object> input = new List<object>
            {
                new { type = "text", text, text_elements = Array.Empty<object>() },
            };
            if (image is not null)
                input.Add(new { type = "localImage", path = image.Path });

            JsonElement result = await rpc.RequestAsync("turn/start", new
            {
                threadId,
                input,
            }, TimeSpan.FromSeconds(60), ct);

            if (result.ValueKind == JsonValueKind.Object &&
                result.TryGetProperty("turn", out JsonElement turn) &&
                turn.TryGetProperty("id", out JsonElement turnId))
            {
                session.CurrentTurnId = turnId.GetString();
            }
        }
        catch
        {
            _active.TryRemove(threadId, out _);
            session.Busy = false;
            await activity.FinishAsync();
            await streamer.FinishAsync();
            throw;
        }
    }

    /// <summary>Interrupts the active Codex turn.</summary>
    public async Task InterruptAsync(SessionRuntime session)
    {
        CodexRpcClient? rpc = _rpc;
        string? turnId = session.CurrentTurnId;
        string? threadId = session.Record.EngineSessionId;
        if (rpc is null || turnId is null || threadId is null) return;
        await rpc.RequestAsync("turn/interrupt", new { threadId, turnId }, TimeSpan.FromSeconds(15));
    }

    /// <summary>Starts or resumes the Codex thread.</summary>
    private async Task<string> EnsureThreadAsync(SessionRuntime session, CodexRpcClient rpc, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(session.Record.EngineSessionId))
        {
            try
            {
                JsonElement resumed = await rpc.RequestAsync("thread/resume", new
                {
                    threadId = session.Record.EngineSessionId,
                    cwd = session.Record.Cwd,
                    approvalPolicy = "on-request",
                    sandbox = "workspace-write",
                }, TimeSpan.FromSeconds(60), ct);
                if (resumed.ValueKind == JsonValueKind.Object &&
                    resumed.TryGetProperty("thread", out JsonElement rt) &&
                    rt.TryGetProperty("id", out JsonElement rid))
                    return rid.GetString()!;
                return session.Record.EngineSessionId;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Could not resume Codex thread {session.Record.EngineSessionId}: {ex.Message}");
            }
        }

        Dictionary<string, object?> threadParams = new Dictionary<string, object?>
        {
            ["cwd"] = session.Record.Cwd,
            ["approvalPolicy"] = "on-request",
            ["sandbox"] = "workspace-write",
            ["serviceName"] = "pocketpilot",
        };
        if (!string.IsNullOrWhiteSpace(config.CodexModel))
            threadParams["model"] = config.CodexModel;

        JsonElement started = await rpc.RequestAsync("thread/start", threadParams, TimeSpan.FromSeconds(60), ct);

        if (started.ValueKind != JsonValueKind.Object ||
            !started.TryGetProperty("thread", out JsonElement thread) ||
            !thread.TryGetProperty("id", out JsonElement id) ||
            id.GetString() is not { Length: > 0 } threadId)
            throw new InvalidOperationException("Codex did not return a thread id.");

        session.SetEngineSessionId(threadId);
        return threadId;
    }

    /// <summary>Starts the shared Codex app-server process if needed.</summary>
    private async Task<CodexRpcClient> EnsureRpcAsync(CancellationToken ct)
    {
        if (_rpc is not null) return _rpc;
        await _rpcLock.WaitAsync(ct);
        try
        {
            if (_rpc is not null) return _rpc;
            CodexRpcClient rpc = new CodexRpcClient(config);
            rpc.NotificationHandler = OnNotification;
            rpc.ServerRequestHandler = OnServerRequest;
            rpc.Exited += () =>
            {
                _rpc = null;
                foreach (KeyValuePair<string, ActiveTurn> pair in _active)
                {
                    if (_active.TryRemove(pair.Key, out ActiveTurn? active))
                    {
                        active.Streamer.Append("\n\nCodex app-server stopped.");
                        active.Session.Busy = false;
                        _ = active.Activity.FinishAsync();
                        _ = active.Streamer.FinishAsync();
                    }
                }
            };
            await rpc.StartAsync(ct);
            _rpc = rpc;
            return rpc;
        }
        finally
        {
            _rpcLock.Release();
        }
    }

    /// <summary>Routes Codex notifications to their handlers.</summary>
    private void OnNotification(string method, JsonElement p)
    {
        switch (method)
        {
            case "turn/started":
                HandleTurnStarted(p);
                break;
            case "item/started":
                HandleItemStarted(p);
                break;
            case "item/agentMessage/delta":
                HandleDelta(p);
                break;
            case "item/commandExecution/outputDelta":
                HandleCommandOutput(p);
                break;
            case "item/completed":
                HandleItemCompleted(p);
                break;
            case "turn/completed":
                HandleTurnCompleted(p);
                break;
            case "error":
                HandleError(p);
                break;
        }
    }

    /// <summary>Records the active turn id.</summary>
    private void HandleTurnStarted(JsonElement p)
    {
        string? threadId = Str(p, "threadId");
        if (threadId is null || !_active.TryGetValue(threadId, out ActiveTurn? active)) return;
        string? turnId = p.TryGetProperty("turn", out JsonElement turn) ? Str(turn, "id") : null;
        active.Session.CurrentTurnId = turnId;
    }

    /// <summary>Adds a tool item to the activity feed.</summary>
    private void HandleItemStarted(JsonElement p)
    {
        if (!p.TryGetProperty("item", out JsonElement item)) return;
        string? id = Str(item, "id");
        if (id is not null) _items[id] = item.Clone();

        string? threadId = Str(p, "threadId");
        if (threadId is null || !_active.TryGetValue(threadId, out ActiveTurn? active)) return;

        string? type = Str(item, "type");
        switch (type)
        {
            case "commandExecution":
                string command = Str(item, "command") ?? "";
                active.Activity.Add("$ " + OneLine(command, 300));
                if (id is not null) _commandOutputs[id] = new System.Text.StringBuilder();
                break;
            case "fileChange":
                active.Activity.Add("✎ " + DescribeChanges(item));
                break;
            case "mcpToolCall":
                active.Activity.Add($"🔧 {Str(item, "server") ?? "mcp"}.{Str(item, "tool") ?? "tool"}");
                break;
            case "webSearch":
                active.Activity.Add("🔎 web search");
                break;
            case "reasoning":
                active.Activity.Add("… thinking");
                break;
            case "plan":
                active.Activity.Add("📝 planning");
                break;
            case "dynamicToolCall":
                active.Activity.Add($"🔧 {Str(item, "tool") ?? "tool"}");
                break;
        }
    }

    /// <summary>Streams assistant message text.</summary>
    private void HandleDelta(JsonElement p)
    {
        string? threadId = Str(p, "threadId");
        string? delta = Str(p, "delta");
        if (threadId is null || delta is null || !_active.TryGetValue(threadId, out ActiveTurn? active)) return;

        string? itemId = Str(p, "itemId");
        if (itemId is not null)
        {
            ConcurrentDictionary<string, byte> set = _deltaItems.GetOrAdd(threadId, _ => new ConcurrentDictionary<string, byte>());
            set[itemId] = 0;
        }
        active.Streamer.Append(delta);
    }

    /// <summary>Lists changed files for the activity feed.</summary>
    private static string DescribeChanges(JsonElement item)
    {
        if (!item.TryGetProperty("changes", out JsonElement changes) || changes.ValueKind != JsonValueKind.Array)
            return "file change";
        List<string> paths = new List<string>();
        foreach (JsonElement change in changes.EnumerateArray())
        {
            if (change.ValueKind == JsonValueKind.Object && Str(change, "path") is { } path)
                paths.Add(Short(path, 70));
            if (paths.Count >= 4) break;
        }
        return paths.Count == 0 ? "file change" : string.Join(", ", paths);
    }

    /// <summary>Shows live command output in the activity feed.</summary>
    private void HandleCommandOutput(JsonElement p)
    {
        string? threadId = Str(p, "threadId");
        string? itemId = Str(p, "itemId");
        string? delta = Str(p, "delta");
        if (threadId is null || itemId is null || delta is null) return;
        if (!_active.TryGetValue(threadId, out ActiveTurn? active)) return;

        StringBuilder buffer = _commandOutputs.GetOrAdd(itemId, _ => new System.Text.StringBuilder());
        lock (buffer)
        {
            if (buffer.Length < 12000) buffer.Append(delta);
        }
        string tail;
        lock (buffer) tail = Tail(buffer.ToString(), 1200);
        active.Activity.SetLiveOutput(tail);
    }

    /// <summary>Shows tool completion status and saves assistant text.</summary>
    private void HandleItemCompleted(JsonElement p)
    {
        if (!p.TryGetProperty("item", out JsonElement item)) return;
        string? type = Str(item, "type");
        string? id = Str(item, "id");
        string threadId = Str(p, "threadId") ?? "";
        _active.TryGetValue(threadId, out ActiveTurn? active);

        if (type == "agentMessage" && id is not null)
        {
            bool hadDelta = _deltaItems.TryGetValue(threadId, out ConcurrentDictionary<string, byte>? set) && set.ContainsKey(id);
            if (!hadDelta && Str(item, "text") is { Length: > 0 } text && active is not null)
                active.Streamer.Append(text);
        }
        else if (active is not null)
        {
            switch (type)
            {
                case "commandExecution":
                {
                    active.Activity.ClearLiveOutput();
                        string status = Str(item, "status") ?? "";
                        int? exit = item.TryGetProperty("exitCode", out JsonElement ec) && ec.TryGetInt32(out int code) ? code : (int?)null;
                        string duration = item.TryGetProperty("durationMs", out JsonElement dm) && dm.TryGetInt64(out long ms)
                        ? $" · {ms / 1000.0:0.0}s" : "";
                        string line = status == "completed"
                        ? (exit is 0 or null ? "  ✓ done" : $"  ✗ exit {exit}")
                        : $"  ✗ {status}";
                    active.Activity.Add(line + duration);

                        string? output = Str(item, "aggregatedOutput");
                    if (string.IsNullOrWhiteSpace(output) && id is not null &&
                        _commandOutputs.TryGetValue(id, out StringBuilder? buffer))
                        lock (buffer) output = buffer.ToString();
                    if (!string.IsNullOrWhiteSpace(output))
                        active.Activity.Add("  ↳ " + OneLine(Tail(output.Trim(), 220), 220));
                    break;
                }
                case "fileChange":
                {
                        string status = Str(item, "status") ?? "";
                    active.Activity.Add(status == "completed" ? "  ✓ applied" : $"  ✗ {status}");
                    break;
                }
                case "mcpToolCall":
                {
                        string status = Str(item, "status") ?? "";
                    active.Activity.Add(status == "completed" ? "  ✓ done" : $"  ✗ {status}");
                    break;
                }
            }
        }

        if (id is not null)
        {
            _items.TryRemove(id, out _);
            _commandOutputs.TryRemove(id, out _);
        }
    }

    /// <summary>Finishes the turn and its Telegram messages.</summary>
    private void HandleTurnCompleted(JsonElement p)
    {
        string? threadId = Str(p, "threadId");
        if (threadId is null || !_active.TryRemove(threadId, out ActiveTurn? active)) return;

        JsonElement turn = p.TryGetProperty("turn", out JsonElement t) ? t : default;
        string? status = Str(turn, "status");
        if (status is "failed" or "interrupted")
        {
            string error = turn.ValueKind == JsonValueKind.Object && turn.TryGetProperty("error", out JsonElement e)
                ? (Str(e, "message") ?? e.GetRawText())
                : status;
            active.Streamer.Append($"\n\nTurn {status}: {error}");
        }

        active.Session.CurrentTurnId = null;
        active.Session.Busy = false;
        active.Session.StopRequested = false;
        active.Activity.ClearLiveOutput();
        _deltaItems.TryRemove(threadId, out _);
        _ = active.Activity.FinishAsync();
        _ = active.Streamer.FinishAsync();
    }

    /// <summary>Shows a final Codex error.</summary>
    private void HandleError(JsonElement p)
    {
        string message = p.TryGetProperty("error", out JsonElement err)
            ? (Str(err, "message") ?? err.GetRawText())
            : (Str(p, "message") ?? p.GetRawText());
        if (message.Length > 600) message = message[..600] + "...";
        bool willRetry = p.TryGetProperty("willRetry", out JsonElement wr) && wr.ValueKind == JsonValueKind.True;
        Log.Error($"Codex error: {message}");
        if (willRetry) return;
        string? threadId = Str(p, "threadId");
        if (threadId is not null && _active.TryGetValue(threadId, out ActiveTurn? active))
            active.Streamer.Append($"\n\nError: {message}");
    }

    /// <summary>
    /// Sends a Codex request_user_input question to Telegram and converts the
    /// selection into Codex's answer map (question id -> answers array).
    /// </summary>
    private async Task<JsonElement> RequestUserInputAsync(JsonElement p, ActiveTurn? active)
    {
        Dictionary<string, object> answers = new Dictionary<string, object>();

        if (!p.TryGetProperty("questions", out JsonElement questions) || questions.ValueKind != JsonValueKind.Array)
            return JsonSerializer.SerializeToElement(new { answers });

        List<(string Id, string Text, bool Secret)> mapping = new List<(string, string, bool)>();
        foreach (JsonElement q in questions.EnumerateArray())
        {
            if (q.ValueKind != JsonValueKind.Object) continue;
            string id = Str(q, "id") ?? "";
            string text = Str(q, "question") ?? "";
            bool secret = q.TryGetProperty("isSecret", out JsonElement s) && s.ValueKind == JsonValueKind.True;
            if (id.Length > 0) mapping.Add((id, text, secret));
        }
        if (mapping.Count == 0) return JsonSerializer.SerializeToElement(new { answers });

        if (mapping.Any(m => m.Secret))
        {
            active?.Activity.Add("❓ secret question - cannot be answered from Telegram");
            active?.Streamer.Append("\n\n(Codex asked for a secret value; Telegram stores chats in the cloud, so it was left blank.)");
            return JsonSerializer.SerializeToElement(new { answers });
        }

        active?.Activity.Add("❓ waiting for answer");
        ApprovalRequest request = new ApprovalRequest(
            "codex",
            active?.Session.Record.Cwd ?? "",
            "request_user_input",
            p,
            active?.Session.Label);
        QuestionOutcome? outcome = await broker.AskQuestionsAsync(request);
        if (outcome is null || outcome.Answers.Count == 0)
        {
            active?.Activity.Add("  ✗ no answer");
            return JsonSerializer.SerializeToElement(new { answers });
        }

        // The broker reports answers keyed by question text; match them back to Codex question ids.
        List<(string Id, string Text)> remaining = mapping.Select(m => (m.Id, m.Text)).ToList();
        foreach ((string question, string answer) in outcome.Answers)
        {
            int index = remaining.FindIndex(m => string.Equals(m.Text, question, StringComparison.Ordinal));
            if (index < 0) index = 0;
            (string id, _) = remaining[index];
            remaining.RemoveAt(index);
            answers[id] = new { answers = new[] { answer } };
        }

        active?.Activity.Add($"  ✓ answered ({answers.Count})");
        return JsonSerializer.SerializeToElement(new { answers });
    }

    /// <summary>Answers Codex approval and input requests from Telegram.</summary>
    private async Task<JsonElement?> OnServerRequest(string method, JsonElement p)
    {
        switch (method)
        {
            case "item/commandExecution/requestApproval":
            {
                    string? threadId = Str(p, "threadId");
                _active.TryGetValue(threadId ?? "", out ActiveTurn? active);
                JsonObject input = new JsonObject
                {
                    ["command"] = Str(p, "command"),
                    ["cwd"] = Str(p, "cwd"),
                    ["reason"] = Str(p, "reason"),
                };
                active?.Activity.Add("⏸ waiting for approval");
                    ApprovalDecision decision = await broker.RequestAsync(new ApprovalRequest(
                    "codex",
                    Str(p, "cwd") ?? active?.Session.Record.Cwd ?? "",
                    "Command",
                    JsonSerializer.SerializeToElement(input),
                    active?.Session.Label));
                active?.Activity.Add(decision == ApprovalDecision.Allow ? "  ✓ approved" : "  ✗ denied");
                return JsonSerializer.SerializeToElement(new
                {
                    decision = decision == ApprovalDecision.Allow ? "accept" : "decline",
                });
            }
            case "item/fileChange/requestApproval":
            {
                    string? threadId = Str(p, "threadId");
                _active.TryGetValue(threadId ?? "", out ActiveTurn? active);
                    string? itemId = Str(p, "itemId");
                JsonElement input;
                if (itemId is not null && _items.TryGetValue(itemId, out JsonElement item))
                    input = item;
                else
                    input = JsonSerializer.SerializeToElement(new { reason = Str(p, "reason") });
                active?.Activity.Add("⏸ waiting for approval");
                    ApprovalDecision decision = await broker.RequestAsync(new ApprovalRequest(
                    "codex",
                    active?.Session.Record.Cwd ?? "",
                    "File changes",
                    input,
                    active?.Session.Label));
                active?.Activity.Add(decision == ApprovalDecision.Allow ? "  ✓ approved" : "  ✗ denied");
                return JsonSerializer.SerializeToElement(new
                {
                    decision = decision == ApprovalDecision.Allow ? "accept" : "decline",
                });
            }
            case "item/permissions/requestApproval":
            {
                    string? threadId = Str(p, "threadId");
                _active.TryGetValue(threadId ?? "", out ActiveTurn? active);
                JsonObject input = new JsonObject
                {
                    ["reason"] = Str(p, "reason"),
                    ["permissions"] = p.TryGetProperty("permissions", out JsonElement perms)
                        ? JsonNode.Parse(perms.GetRawText())
                        : null,
                };
                    ApprovalDecision decision = await broker.RequestAsync(new ApprovalRequest(
                    "codex",
                    Str(p, "cwd") ?? active?.Session.Record.Cwd ?? "",
                    "Permissions",
                    JsonSerializer.SerializeToElement(input),
                    active?.Session.Label));

                Dictionary<string, object?> granted = new Dictionary<string, object?>();
                if (decision == ApprovalDecision.Allow && p.TryGetProperty("permissions", out JsonElement requested) &&
                    requested.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty prop in requested.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Null)
                            granted[prop.Name] = prop.Value.Clone();
                    }
                }
                return JsonSerializer.SerializeToElement(new { permissions = granted, scope = "turn" });
            }
            case "item/tool/requestUserInput":
            {
                string? threadId = Str(p, "threadId");
                _active.TryGetValue(threadId ?? "", out ActiveTurn? active);
                return await RequestUserInputAsync(p, active);
            }
            case "mcpServer/elicitation/request":
                return JsonSerializer.SerializeToElement(new { action = "decline", content = (object?)null });
            default:
                Log.Debug($"Unhandled Codex server request: {method}");
                return null;
        }
    }

    /// <summary>Lists recent Codex threads for the attach picker.</summary>
    public async Task<IReadOnlyList<CodexThreadInfo>> ListThreadsAsync(int limit = 10, CancellationToken ct = default)
    {
        CodexRpcClient rpc = await EnsureRpcAsync(ct);
        JsonElement response = await rpc.RequestAsync("thread/list", new
        {
            limit,
            sortKey = "updated_at",
            sortDirection = "desc",
        }, TimeSpan.FromSeconds(30), ct);

        List<CodexThreadInfo> result = new List<CodexThreadInfo>();
        if (response.ValueKind != JsonValueKind.Object ||
            !response.TryGetProperty("data", out JsonElement data) ||
            data.ValueKind != JsonValueKind.Array)
            return result;

        foreach (JsonElement thread in data.EnumerateArray())
        {
            CodexThreadInfo? info = ParseThread(thread);
            if (info is null) continue;
            if (!config.IsPathAllowed(info.Cwd)) continue;
            if (!Directory.Exists(info.Cwd)) continue;
            result.Add(info);
            if (result.Count >= limit) break;
        }
        return result;
    }

    /// <summary>Reads metadata for one Codex thread.</summary>
    public async Task<CodexThreadInfo?> ReadThreadAsync(string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Length > 100 ||
            !id.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'))
            return null;

        CodexRpcClient rpc = await EnsureRpcAsync(ct);
        try
        {
            JsonElement response = await rpc.RequestAsync("thread/read", new
            {
                threadId = id,
                includeTurns = false,
            }, TimeSpan.FromSeconds(30), ct);
            if (response.ValueKind != JsonValueKind.Object ||
                !response.TryGetProperty("thread", out JsonElement thread))
                return null;
            CodexThreadInfo? info = ParseThread(thread);
            if (info is null || !config.IsPathAllowed(info.Cwd)) return null;
            return info;
        }
        catch (Exception ex)
        {
            Log.Debug($"Codex thread/read {id} failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Parses thread metadata from JSON.</summary>
    private static CodexThreadInfo? ParseThread(JsonElement thread)
    {
        if (thread.ValueKind != JsonValueKind.Object) return null;
        string? id = Str(thread, "id");
        string? cwd = Str(thread, "cwd");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(cwd)) return null;

        string? title = Str(thread, "name");
        if (string.IsNullOrWhiteSpace(title)) title = Str(thread, "preview");
        if (string.IsNullOrWhiteSpace(title)) title = "(no preview)";
        title = title.Replace('\n', ' ').Replace('\r', ' ').Trim();
        if (title.Length > 110) title = title[..110] + "...";

        DateTimeOffset updated = DateTimeOffset.MinValue;
        if (thread.TryGetProperty("updatedAt", out JsonElement u) && u.TryGetInt64(out long seconds))
            updated = DateTimeOffset.FromUnixTimeSeconds(seconds);

        return new CodexThreadInfo(id, Path.GetFullPath(cwd), title, updated);
    }

    /// <summary>Reads a string field from JSON.</summary>
    private static string? Str(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object &&
           obj.TryGetProperty(name, out JsonElement value) &&
           value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>Collapses text into one short line.</summary>
    private static string OneLine(string text, int max)
    {
        string value = text.Replace("\r", "").Replace("\n", " ⏎ ").Trim();
        while (value.Contains("  ", StringComparison.Ordinal))
            value = value.Replace("  ", " ", StringComparison.Ordinal);
        return Short(value, max);
    }

    /// <summary>Truncates text to a maximum length.</summary>
    private static string Short(string text, int max)
        => text.Length <= max ? text : text[..max] + "...";

    /// <summary>Returns the end of text without splitting a surrogate pair.</summary>
    private static string Tail(string text, int max)
    {
        if (text.Length <= max) return text;
        int start = text.Length - max;
        if (char.IsLowSurrogate(text[start])) start++;
        return text[start..];
    }

    /// <summary>Stops the app-server process.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_rpc is not null) await _rpc.DisposeAsync();
        _rpc = null;
        _rpcLock.Dispose();
    }
}
