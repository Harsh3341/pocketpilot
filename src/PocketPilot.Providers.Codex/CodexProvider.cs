using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PocketPilot.Contracts;
using PocketPilot.Core;

namespace PocketPilot.Providers.Codex;

/// <summary>
/// Channel-independent Codex agent provider backed by codex app-server JSON-RPC.
/// </summary>
public sealed class CodexProvider(AppConfig config, IApprovalService approvals) : IAgentProvider, IAgentModelCatalog, IAgentUsageLimits
{
    private sealed class ActiveTurn
    {
        /// <summary>
        /// Gets, sets, or exposes the init member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public required ProviderTurnContext Context { get; init; }
        /// <summary>
        /// Gets, sets, or exposes the init member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public required ITurnEventSink Sink { get; init; }
        /// <summary>
        /// Gets, sets, or exposes the init member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public required TaskCompletionSource Completion { get; init; }
        /// <summary>
        /// Gets, sets, or exposes the init member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public required CodexUsageTracker UsageTracker { get; init; }
        /// <summary>
        /// Gets, sets, or exposes the init member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public string? Model { get; init; }
        /// <summary>
        /// Gets, sets, or exposes the set member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public string? ProviderTurnId { get; set; }
    }

    private readonly SemaphoreSlim _rpcLock = new(1, 1);
    private readonly ConcurrentDictionary<string, ActiveTurn> _active = new();
    private readonly ConcurrentDictionary<string, JsonElement> _items = new();
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _deltaItems = new();
    private readonly ConcurrentDictionary<string, StringBuilder> _commandOutputs = new();
    private CodexRpcClient? _rpc;
    /// <summary>
    /// Gets, sets, or exposes the Name member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public string Name => "codex";
    /// <summary>
    /// Performs the GetUsageLimitsAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task<ProviderLimitsDto?> GetUsageLimitsAsync(CancellationToken ct = default)
    {
        CodexRpcClient rpc = await EnsureRpcAsync(ct);
        JsonElement response = await rpc.RequestAsync("account/rateLimits/read", null, TimeSpan.FromSeconds(15), ct);
        if (response.ValueKind != JsonValueKind.Object) return null;
        JsonElement limits = response.TryGetProperty("rateLimitsByLimitId", out JsonElement byId) && byId.ValueKind == JsonValueKind.Object
            ? byId
            : response.TryGetProperty("rateLimits", out JsonElement primary) && primary.ValueKind == JsonValueKind.Object
                ? primary
                : default;
        if (limits.ValueKind != JsonValueKind.Object) return null;

        List<ProviderLimitWindowDto> windows = [];
        foreach (JsonProperty limit in limits.EnumerateObject())
        {
            if (limit.Value.ValueKind != JsonValueKind.Object) continue;
            foreach (string windowName in new[] { "primary", "secondary" })
            {
                if (!limit.Value.TryGetProperty(windowName, out JsonElement window) || window.ValueKind != JsonValueKind.Object ||
                    !window.TryGetProperty("usedPercent", out JsonElement used) || !used.TryGetDouble(out double usedPercent)) continue;
                DateTimeOffset? reset = null;
                if (window.TryGetProperty("resetsAt", out JsonElement resetEl) && resetEl.TryGetInt64(out long seconds) &&
                    seconds is >= 0 and <= 253402300799)
                    reset = DateTimeOffset.FromUnixTimeSeconds(seconds);
                int? duration = window.TryGetProperty("windowDurationMins", out JsonElement durationEl) && durationEl.TryGetInt32(out int mins)
                    ? mins
                    : null;
                string name = limit.Name == "codex" ? windowName : $"{limit.Name} {windowName}";
                windows.Add(new ProviderLimitWindowDto(name, Math.Clamp(usedPercent, 0, 100), reset, duration));
            }
        }

        return new ProviderLimitsDto(Name, windows, DateTimeOffset.UtcNow,
            windows.Count == 0 ? "Rate limits are not available for this Codex account." : null);
    }
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public async Task<IReadOnlyList<ProviderModelDto>> ListModelsAsync(CancellationToken ct = default)
    {
        CodexRpcClient rpc = await EnsureRpcAsync(ct);
        List<ProviderModelDto> models = [];
        string? cursor = null;
        do
        {
            JsonElement response = await rpc.RequestAsync("model/list", new { cursor },
                TimeSpan.FromSeconds(15), ct);
            if (response.ValueKind != JsonValueKind.Object ||
                !response.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("Codex returned an invalid model catalog.");

            foreach (JsonElement entry in data.EnumerateArray())
            {
                string? id = Str(entry, "model") ?? Str(entry, "id");
                if (string.IsNullOrWhiteSpace(id)) continue;
                List<string> efforts = [];
                if (entry.TryGetProperty("supportedReasoningEfforts", out JsonElement options) &&
                    options.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement option in options.EnumerateArray())
                    {
                        if (Str(option, "reasoningEffort") is { Length: > 0 } effort)
                            efforts.Add(effort);
                    }
                }
                models.Add(new ProviderModelDto(id, Str(entry, "displayName") ?? id, efforts,
                    Str(entry, "defaultReasoningEffort")));
            }
            cursor = Str(response, "nextCursor");
        } while (!string.IsNullOrEmpty(cursor));

        return models;
    }
    /// <summary>
    /// Performs the RunTurnAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
    {
        CodexRpcClient rpc = await EnsureRpcAsync(ct);
        bool resumedThread = !string.IsNullOrWhiteSpace(context.Session.EngineSessionId);
        (string threadId, string? threadModel) = await EnsureThreadAsync(context, rpc, ct);

        ActiveTurn active = new ActiveTurn
        {
            Context = context,
            Sink = sink,
            Completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            UsageTracker = new CodexUsageTracker(resumedThread),
            Model = context.ModelOptions?.Model ?? threadModel,
        };
        _active[threadId] = active;

        try
        {
            List<object> input = new()
            {
                new { type = "text", text = PromptForMode(context), text_elements = Array.Empty<object>() },
            };
            if (context.Attachment is not null)
                input.Add(new { type = "localImage", path = context.Attachment.Path });

            Dictionary<string, object> turnParams = new()
            {
                ["threadId"] = threadId,
                ["input"] = input,
            };
            if (context.ModelOptions?.Model is { } model) turnParams["model"] = model;
            if (context.ModelOptions?.Effort is { } effort) turnParams["effort"] = effort;
            JsonElement result = await rpc.RequestAsync("turn/start", turnParams, TimeSpan.FromSeconds(60), ct);

            if (result.ValueKind == JsonValueKind.Object &&
                result.TryGetProperty("turn", out JsonElement turn) &&
                turn.TryGetProperty("id", out JsonElement turnId))
            {
                active.ProviderTurnId = turnId.GetString();
                context.OnProviderTurnId(active.ProviderTurnId);
            }

            await active.Completion.Task.WaitAsync(ct);
        }
        catch
        {
            _active.TryRemove(threadId, out _);
            _deltaItems.TryRemove(threadId, out _);
            throw;
        }
    }
    /// <summary>
    /// Performs the InterruptAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default)
    {
        CodexRpcClient? rpc = _rpc;
        string? threadId = session.EngineSessionId;
        if (rpc is null || string.IsNullOrWhiteSpace(providerTurnId) || string.IsNullOrWhiteSpace(threadId)) return;
        await rpc.RequestAsync("turn/interrupt", new { threadId, turnId = providerTurnId }, TimeSpan.FromSeconds(15), ct);
    }
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public async Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default)
    {
        CodexRpcClient rpc = await EnsureRpcAsync(ct);
        JsonElement response = await rpc.RequestAsync("thread/list", new
        {
            limit,
            sortKey = "updated_at",
            sortDirection = "desc",
        }, TimeSpan.FromSeconds(30), ct);

        List<SavedSessionInfoDto> result = new();
        if (response.ValueKind != JsonValueKind.Object ||
            !response.TryGetProperty("data", out JsonElement data) ||
            data.ValueKind != JsonValueKind.Array)
            return result;

        foreach (JsonElement thread in data.EnumerateArray())
        {
            SavedSessionInfoDto? info = ParseThread(thread);
            if (info is null) continue;
            if (!config.IsPathAllowed(info.Cwd)) continue;
            if (!Directory.Exists(info.Cwd)) continue;
            result.Add(info);
            if (result.Count >= limit) break;
        }
        return result;
    }
    /// <summary>
    /// Performs the FindSavedSessionAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(engineSessionId) || engineSessionId.Length > 100 ||
            !engineSessionId.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'))
            return null;

        CodexRpcClient rpc = await EnsureRpcAsync(ct);
        try
        {
            JsonElement response = await rpc.RequestAsync("thread/read", new
            {
                threadId = engineSessionId,
                includeTurns = false,
            }, TimeSpan.FromSeconds(30), ct);
            if (response.ValueKind != JsonValueKind.Object ||
                !response.TryGetProperty("thread", out JsonElement thread))
                return null;
            SavedSessionInfoDto? info = ParseThread(thread);
            if (info is null || !config.IsPathAllowed(info.Cwd)) return null;
            return info;
        }
        catch (Exception ex)
        {
            Log.Debug($"Codex thread/read {engineSessionId} failed: {ex.Message}");
            return null;
        }
    }

    private async Task<(string Id, string? Model)> EnsureThreadAsync(ProviderTurnContext context, CodexRpcClient rpc, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(context.Session.EngineSessionId))
        {
            try
            {
                JsonElement resumed = await rpc.RequestAsync("thread/resume", new
                {
                    threadId = context.Session.EngineSessionId,
                    cwd = context.Session.Cwd,
                    approvalPolicy = "on-request",
                    sandbox = context.Session.TaskMode == AgentTaskMode.Plan ? "read-only" : "workspace-write",
                }, TimeSpan.FromSeconds(60), ct);
                string? resumedId = resumed.ValueKind == JsonValueKind.Object && resumed.TryGetProperty("thread", out JsonElement resumedThread)
                    ? Str(resumedThread, "id")
                    : null;
                return (resumedId ?? context.Session.EngineSessionId, Str(resumed, "model"));
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Could not resume Codex thread {context.Session.EngineSessionId}: {ex.Message}");
            }
        }

        Dictionary<string, object?> threadParams = new()
        {
            ["cwd"] = context.Session.Cwd,
            ["approvalPolicy"] = "on-request",
            ["sandbox"] = context.Session.TaskMode == AgentTaskMode.Plan ? "read-only" : "workspace-write",
            ["serviceName"] = "pocketpilot",
        };
        string? requestedModel = context.ModelOptions?.Model ?? config.CodexModel;
        if (!string.IsNullOrWhiteSpace(requestedModel))
            threadParams["model"] = requestedModel;

        JsonElement started = await rpc.RequestAsync("thread/start", threadParams, TimeSpan.FromSeconds(60), ct);
        if (started.ValueKind != JsonValueKind.Object ||
            !started.TryGetProperty("thread", out JsonElement thread) ||
            !thread.TryGetProperty("id", out JsonElement id) ||
            id.GetString() is not { Length: > 0 } threadId)
            throw new InvalidOperationException("Codex did not return a thread id.");

        context.OnEngineSessionId(threadId);
        return (threadId, Str(started, "model") ?? requestedModel);
    }

    private static string PromptForMode(ProviderTurnContext context)
        => context.Session.TaskMode == AgentTaskMode.Plan
            ? "Plan mode is active. Inspect the workspace and reason about the requested work, but do not edit files or run commands that change state. Return a concise, ordered implementation plan with likely files and verification steps.\n\n" + context.Prompt
            : context.Prompt;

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
                        active.Completion.TrySetException(new InvalidOperationException("Codex app-server stopped."));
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
            case "thread/tokenUsage/updated":
            case "token_count":
                HandleTokenUsage(p);
                break;
            case "error":
                HandleError(p);
                break;
        }
    }

    private void HandleTokenUsage(JsonElement p)
    {
        ActiveTurn? active = null;
        string? threadId = Str(p, "threadId");
        if (threadId is not null)
        {
            _active.TryGetValue(threadId, out active);
        }
        else
        {
            var activeTurns = _active.Values;
            if (activeTurns.Count == 1) active = activeTurns.First();
        }
        if (active is null) return;
        if (Str(p, "turnId") is { } turnId && active.ProviderTurnId is { } currentTurnId && turnId != currentTurnId)
            return;

        if (active.UsageTracker.Observe(p, active.Model) is { } usage)
        {
            active.Sink.Publish(new TurnUsageEvent(
                active.Context.Session.Id,
                active.Context.TurnId,
                usage,
                DateTimeOffset.UtcNow));
        }
    }

    private void HandleTurnStarted(JsonElement p)
    {
        string? threadId = Str(p, "threadId");
        if (threadId is null || !_active.TryGetValue(threadId, out ActiveTurn? active)) return;
        string? turnId = p.TryGetProperty("turn", out JsonElement turn) ? Str(turn, "id") : null;
        active.ProviderTurnId = turnId;
        active.Context.OnProviderTurnId(turnId);
    }

    private void HandleItemStarted(JsonElement p)
    {
        if (!p.TryGetProperty("item", out JsonElement item)) return;
        string? id = Str(item, "id");
        if (id is not null) _items[id] = item.Clone();

        string? threadId = Str(p, "threadId");
        if (threadId is null || !_active.TryGetValue(threadId, out ActiveTurn? active)) return;

        string toolId = id ?? Guid.NewGuid().ToString("N");
        string? type = Str(item, "type");
        switch (type)
        {
            case "commandExecution":
                string command = Str(item, "command") ?? "";
                active.Sink.Publish(new ToolStartedEvent(
                    active.Context.Session.Id,
                    active.Context.TurnId,
                    toolId,
                    "Command",
                    "$ " + OneLine(command, 300),
                    command,
                    DateTimeOffset.UtcNow));
                if (id is not null) _commandOutputs[id] = new StringBuilder();
                break;
            case "fileChange":
                List<string> paths = ExtractChangedPaths(item);
                active.Sink.Publish(new ToolStartedEvent(
                    active.Context.Session.Id,
                    active.Context.TurnId,
                    toolId,
                    "FileChange",
                    "✎ " + (paths.Count == 0 ? "file change" : string.Join(", ", paths.Select(x => Short(x, 70)))),
                    null,
                    DateTimeOffset.UtcNow));
                if (paths.Count > 0)
                {
                    active.Sink.Publish(new FileChangedEvent(
                        active.Context.Session.Id, active.Context.TurnId, paths, "pending", DateTimeOffset.UtcNow));
                }
                break;
            case "mcpToolCall":
                active.Sink.Publish(new ToolStartedEvent(
                    active.Context.Session.Id,
                    active.Context.TurnId,
                    toolId,
                    "McpTool",
                    $"🔧 {Str(item, "server") ?? "mcp"}.{Str(item, "tool") ?? "tool"}",
                    null,
                    DateTimeOffset.UtcNow));
                break;
            case "webSearch":
                active.Sink.Publish(new ActivityNoteEvent(active.Context.Session.Id, active.Context.TurnId, "🔎 web search", DateTimeOffset.UtcNow));
                break;
            case "reasoning":
                active.Sink.Publish(new ActivityNoteEvent(active.Context.Session.Id, active.Context.TurnId, "… thinking", DateTimeOffset.UtcNow));
                break;
            case "plan":
                active.Sink.Publish(new ActivityNoteEvent(active.Context.Session.Id, active.Context.TurnId, "📝 planning", DateTimeOffset.UtcNow));
                break;
            case "dynamicToolCall":
                active.Sink.Publish(new ToolStartedEvent(
                    active.Context.Session.Id,
                    active.Context.TurnId,
                    toolId,
                    Str(item, "tool") ?? "tool",
                    $"🔧 {Str(item, "tool") ?? "tool"}",
                    null,
                    DateTimeOffset.UtcNow));
                break;
        }
    }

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
        active.Sink.Publish(new TextDeltaEvent(active.Context.Session.Id, active.Context.TurnId, delta, DateTimeOffset.UtcNow));
    }

    private void HandleCommandOutput(JsonElement p)
    {
        string? threadId = Str(p, "threadId");
        string? itemId = Str(p, "itemId");
        string? delta = Str(p, "delta");
        if (threadId is null || itemId is null || delta is null) return;
        if (!_active.TryGetValue(threadId, out ActiveTurn? active)) return;

        StringBuilder buffer = _commandOutputs.GetOrAdd(itemId, _ => new StringBuilder());
        lock (buffer)
        {
            if (buffer.Length < 12000) buffer.Append(delta);
        }
        string tail;
        lock (buffer) tail = Tail(buffer.ToString(), 1200);
        active.Sink.Publish(new ToolOutputDeltaEvent(
            active.Context.Session.Id, active.Context.TurnId, itemId, tail, DateTimeOffset.UtcNow));
    }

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
                active.Sink.Publish(new TextDeltaEvent(active.Context.Session.Id, active.Context.TurnId, text, DateTimeOffset.UtcNow));
        }
        else if (active is not null)
        {
            string toolId = id ?? "";
            switch (type)
            {
                case "commandExecution":
                {
                    string status = Str(item, "status") ?? "";
                    int? exit = item.TryGetProperty("exitCode", out JsonElement ec) && ec.TryGetInt32(out int code) ? code : null;
                    long? durationMs = item.TryGetProperty("durationMs", out JsonElement dm) && dm.TryGetInt64(out long ms) ? ms : null;
                    string duration = durationMs is not null ? $" · {durationMs.Value / 1000.0:0.0}s" : "";
                    bool isError = status != "completed" || (exit is not null && exit != 0);
                    string line = (status == "completed"
                        ? (exit is 0 or null ? "  ✓ done" : $"  ✗ exit {exit}")
                        : $"  ✗ {status}") + duration;

                    string? output = Str(item, "aggregatedOutput");
                    if (string.IsNullOrWhiteSpace(output) && id is not null &&
                        _commandOutputs.TryGetValue(id, out StringBuilder? buffer))
                        lock (buffer) output = buffer.ToString();
                    string? outputTail = !string.IsNullOrWhiteSpace(output) ? OneLine(Tail(output.Trim(), 220), 220) : null;

                    active.Sink.Publish(new ToolCompletedEvent(
                        active.Context.Session.Id,
                        active.Context.TurnId,
                        toolId,
                        isError,
                        line,
                        outputTail,
                        exit,
                        durationMs,
                        DateTimeOffset.UtcNow));
                    break;
                }
                case "fileChange":
                {
                    string status = Str(item, "status") ?? "";
                    bool isError = status != "completed";
                    active.Sink.Publish(new ToolCompletedEvent(
                        active.Context.Session.Id,
                        active.Context.TurnId,
                        toolId,
                        isError,
                        isError ? $"  ✗ {status}" : "  ✓ applied",
                        null,
                        null,
                        null,
                        DateTimeOffset.UtcNow));
                    List<string> paths = ExtractChangedPaths(item);
                    if (paths.Count > 0)
                    {
                        active.Sink.Publish(new FileChangedEvent(
                            active.Context.Session.Id, active.Context.TurnId, paths, status, DateTimeOffset.UtcNow));
                    }
                    break;
                }
                case "mcpToolCall":
                {
                    string status = Str(item, "status") ?? "";
                    bool isError = status != "completed";
                    active.Sink.Publish(new ToolCompletedEvent(
                        active.Context.Session.Id,
                        active.Context.TurnId,
                        toolId,
                        isError,
                        isError ? $"  ✗ {status}" : "  ✓ done",
                        null,
                        null,
                        null,
                        DateTimeOffset.UtcNow));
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

    private void HandleTurnCompleted(JsonElement p)
    {
        string? threadId = Str(p, "threadId");
        if (threadId is null || !_active.TryRemove(threadId, out ActiveTurn? active)) return;

        JsonElement turn = p.TryGetProperty("turn", out JsonElement t) ? t : default;
        string? status = Str(turn, "status");
        active.Context.OnProviderTurnId(null);
        _deltaItems.TryRemove(threadId, out _);

        if (status is "failed" or "interrupted")
        {
            string error = turn.ValueKind == JsonValueKind.Object && turn.TryGetProperty("error", out JsonElement e)
                ? (Str(e, "message") ?? e.GetRawText())
                : status;
            if (status == "interrupted")
            {
                active.Sink.Publish(new TextDeltaEvent(
                    active.Context.Session.Id,
                    active.Context.TurnId,
                    $"\n\nTurn {status}: {error}",
                    DateTimeOffset.UtcNow));
                active.Completion.TrySetResult();
            }
            else
            {
                active.Completion.TrySetException(new InvalidOperationException($"Turn {status}: {error}"));
            }
            return;
        }

        active.Completion.TrySetResult();
    }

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
            active.Sink.Publish(new TextDeltaEvent(active.Context.Session.Id, active.Context.TurnId, $"\n\nError: {message}", DateTimeOffset.UtcNow));
    }

    private async Task<JsonElement> RequestUserInputAsync(JsonElement p, ActiveTurn? active)
    {
        Dictionary<string, object> answers = new();
        if (!p.TryGetProperty("questions", out JsonElement questionsEl) || questionsEl.ValueKind != JsonValueKind.Array)
            return JsonSerializer.SerializeToElement(new { answers });

        List<(string Id, string Text, bool Secret)> mapping = new();
        foreach (JsonElement q in questionsEl.EnumerateArray())
        {
            if (q.ValueKind != JsonValueKind.Object) continue;
            string id = Str(q, "id") ?? "";
            string text = Str(q, "question") ?? "";
            bool secret = q.TryGetProperty("isSecret", out JsonElement s) && s.ValueKind == JsonValueKind.True;
            if (id.Length > 0) mapping.Add((id, text, secret));
        }
        if (mapping.Count == 0) return JsonSerializer.SerializeToElement(new { answers });

        List<QuestionItemDto> parsedQuestions = QuestionParser.Parse(p);
        bool hasSecret = mapping.Any(m => m.Secret);

        active?.Sink.Publish(new ActivityNoteEvent(
            active.Context.Session.Id,
            active.Context.TurnId,
            hasSecret ? "❓ waiting for secret answer (local clients only)" : "❓ waiting for answer",
            DateTimeOffset.UtcNow));

        ApprovalRequestContext request = new ApprovalRequestContext(
            "codex",
            active?.Context.Session.Cwd ?? "",
            "request_user_input",
            p,
            active?.Context.Session.Id,
            active?.Context.TurnId,
            active?.Context.Session.EngineSessionId,
            active?.Context.Session.Label);

        IReadOnlyList<QuestionAnswerDto>? outcome = await approvals.AskQuestionsAsync(request, parsedQuestions, hasSecret);
        if (outcome is null || outcome.Count == 0)
        {
            active?.Sink.Publish(new ActivityNoteEvent(active.Context.Session.Id, active.Context.TurnId, "  ✗ no answer", DateTimeOffset.UtcNow));
            return JsonSerializer.SerializeToElement(new { answers });
        }

        List<(string Id, string Text)> remaining = mapping.Select(m => (m.Id, m.Text)).ToList();
        foreach (QuestionAnswerDto pair in outcome)
        {
            int index = remaining.FindIndex(m => string.Equals(m.Text, pair.Question, StringComparison.Ordinal));
            if (index < 0) index = 0;
            (string id, _) = remaining[index];
            remaining.RemoveAt(index);
            answers[id] = new { answers = new[] { pair.Answer } };
        }

        active?.Sink.Publish(new ActivityNoteEvent(active.Context.Session.Id, active.Context.TurnId, $"  ✓ answered ({answers.Count})", DateTimeOffset.UtcNow));
        return JsonSerializer.SerializeToElement(new { answers });
    }

    private async Task<JsonElement?> OnServerRequest(string method, JsonElement p)
    {
        switch (method)
        {
            case "item/commandExecution/requestApproval":
            {
                string? threadId = Str(p, "threadId");
                _active.TryGetValue(threadId ?? "", out ActiveTurn? active);
                JsonObject input = new()
                {
                    ["command"] = Str(p, "command"),
                    ["cwd"] = Str(p, "cwd"),
                    ["reason"] = Str(p, "reason"),
                };
                active?.Sink.Publish(new ActivityNoteEvent(active.Context.Session.Id, active.Context.TurnId, "⏸ waiting for approval", DateTimeOffset.UtcNow));
                ApprovalDecision decision = await approvals.RequestApprovalAsync(new ApprovalRequestContext(
                    "codex",
                    Str(p, "cwd") ?? active?.Context.Session.Cwd ?? "",
                    "Command",
                    JsonSerializer.SerializeToElement(input),
                    active?.Context.Session.Id,
                    active?.Context.TurnId,
                    active?.Context.Session.EngineSessionId,
                    active?.Context.Session.Label));
                active?.Sink.Publish(new ActivityNoteEvent(
                    active.Context.Session.Id,
                    active.Context.TurnId,
                    decision == ApprovalDecision.Allow ? "  ✓ approved" : "  ✗ denied",
                    DateTimeOffset.UtcNow));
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
                JsonElement input = itemId is not null && _items.TryGetValue(itemId, out JsonElement item)
                    ? item
                    : JsonSerializer.SerializeToElement(new { reason = Str(p, "reason") });
                active?.Sink.Publish(new ActivityNoteEvent(active.Context.Session.Id, active.Context.TurnId, "⏸ waiting for approval", DateTimeOffset.UtcNow));
                ApprovalDecision decision = await approvals.RequestApprovalAsync(new ApprovalRequestContext(
                    "codex",
                    active?.Context.Session.Cwd ?? "",
                    "File changes",
                    input,
                    active?.Context.Session.Id,
                    active?.Context.TurnId,
                    active?.Context.Session.EngineSessionId,
                    active?.Context.Session.Label));
                active?.Sink.Publish(new ActivityNoteEvent(
                    active.Context.Session.Id,
                    active.Context.TurnId,
                    decision == ApprovalDecision.Allow ? "  ✓ approved" : "  ✗ denied",
                    DateTimeOffset.UtcNow));
                return JsonSerializer.SerializeToElement(new
                {
                    decision = decision == ApprovalDecision.Allow ? "accept" : "decline",
                });
            }
            case "item/permissions/requestApproval":
            {
                string? threadId = Str(p, "threadId");
                _active.TryGetValue(threadId ?? "", out ActiveTurn? active);
                JsonObject input = new()
                {
                    ["reason"] = Str(p, "reason"),
                    ["permissions"] = p.TryGetProperty("permissions", out JsonElement perms)
                        ? JsonNode.Parse(perms.GetRawText())
                        : null,
                };
                ApprovalDecision decision = await approvals.RequestApprovalAsync(new ApprovalRequestContext(
                    "codex",
                    Str(p, "cwd") ?? active?.Context.Session.Cwd ?? "",
                    "Permissions",
                    JsonSerializer.SerializeToElement(input),
                    active?.Context.Session.Id,
                    active?.Context.TurnId,
                    active?.Context.Session.EngineSessionId,
                    active?.Context.Session.Label));

                Dictionary<string, object?> granted = new();
                if (decision == ApprovalDecision.Allow &&
                    p.TryGetProperty("permissions", out JsonElement requested) &&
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

    private static List<string> ExtractChangedPaths(JsonElement item)
    {
        List<string> paths = new();
        if (!item.TryGetProperty("changes", out JsonElement changes) || changes.ValueKind != JsonValueKind.Array)
            return paths;
        foreach (JsonElement change in changes.EnumerateArray())
        {
            if (change.ValueKind == JsonValueKind.Object && Str(change, "path") is { } path)
                paths.Add(path);
            if (paths.Count >= 10) break;
        }
        return paths;
    }

    private static SavedSessionInfoDto? ParseThread(JsonElement thread)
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

        return new SavedSessionInfoDto("codex", id, Path.GetFullPath(cwd), title, updated);
    }

    private static string? Str(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object &&
           obj.TryGetProperty(name, out JsonElement value) &&
           value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string OneLine(string text, int max)
    {
        string value = text.Replace("\r", "").Replace("\n", " ⏎ ").Trim();
        while (value.Contains("  ", StringComparison.Ordinal))
            value = value.Replace("  ", " ", StringComparison.Ordinal);
        return Short(value, max);
    }

    private static string Short(string text, int max)
        => text.Length <= max ? text : text[..max] + "...";

    private static string Tail(string text, int max)
    {
        if (text.Length <= max) return text;
        int start = text.Length - max;
        if (char.IsLowSurrogate(text[start])) start++;
        return text[start..];
    }
    /// <summary>
    /// Performs the DisposeAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_rpc is not null) await _rpc.DisposeAsync();
        _rpc = null;
        _rpcLock.Dispose();
    }
}
