using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Core;

namespace PocketPilot.Providers.Acp;

/// <summary>
/// Generic Agent Client Protocol (ACP) provider over JSON-RPC 2.0 stdio.
/// Supports any ACP-compatible local agent CLI (e.g., OpenCode, Goose, Gemini CLI ACP).
/// </summary>
public sealed class AcpProvider(AcpProviderConfig config, IApprovalService approvals) : IAgentProvider
{
    private readonly ConcurrentDictionary<string, Process> _runningProcesses = new();
    /// <summary>
    /// Gets, sets, or exposes the Name member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public string Name => config.Name;
    /// <summary>
    /// Performs the RunTurnAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public async Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
    {
        ProcessStartInfo psi = new()
        {
            FileName = config.Command,
            WorkingDirectory = context.Session.Cwd,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string arg in config.Args)
            psi.ArgumentList.Add(arg);

        using Process process = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to launch ACP agent '{config.Name}' ({config.Command}).");

        _runningProcesses[context.Session.Id] = process;
        using CancellationTokenRegistration reg = ct.Register(() => TryKill(process));

        try
        {
            StreamWriter stdin = process.StandardInput;
            StreamReader stdout = process.StandardOutput;
            _ = DrainStderrAsync(process.StandardError, context, sink);

            int nextId = 1;
            async Task WriteRpcAsync(object payload)
            {
                string line = JsonSerializer.Serialize(payload);
                await stdin.WriteLineAsync(line);
                await stdin.FlushAsync();
            }

            HashSet<string> startedTools = new(StringComparer.Ordinal);

            // 1. ACP initialize handshake
            int initId = nextId++;
            await WriteRpcAsync(new
            {
                jsonrpc = "2.0",
                id = initId,
                method = "initialize",
                @params = new
                {
                    protocolVersion = 1,
                    clientInfo = new { name = "PocketPilot", version = "0.3.0" },
                    clientCapabilities = new { },
                },
            });

            JsonElement initRes = await WaitForResponseAsync(stdout, stdin, initId, context, sink, startedTools, ct);
            bool supportsLoadSession = SupportsLoadSession(initRes);

            // 2. Load existing ACP session (if supported by agent) or create a new one.
            // Because each turn spawns a fresh ACP subprocess, reusing EngineSessionId without
            // calling session/load or session/new causes "Session not found" errors on turn 2+.
            string? acpSessionId = null;
            if (!string.IsNullOrWhiteSpace(context.Session.EngineSessionId) && supportsLoadSession)
            {
                try
                {
                    int loadSessionId = nextId++;
                    await WriteRpcAsync(new
                    {
                        jsonrpc = "2.0",
                        id = loadSessionId,
                        method = "session/load",
                        @params = new
                        {
                            sessionId = context.Session.EngineSessionId,
                            cwd = context.Session.Cwd,
                            mcpServers = Array.Empty<object>(),
                        },
                    });

                    await WaitForResponseAsync(
                        stdout,
                        stdin,
                        loadSessionId,
                        context,
                        sink,
                        startedTools,
                        ct,
                        suppressSessionUpdates: true);
                    acpSessionId = context.Session.EngineSessionId;
                }
                catch (AcpRpcException ex)
                {
                    Log.Debug($"[ACP '{config.Name}'] session/load failed for '{context.Session.EngineSessionId}' ({ex.Message}); falling back to session/new.");
                }
            }

            if (string.IsNullOrWhiteSpace(acpSessionId))
            {
                int newSessionId = nextId++;
                await WriteRpcAsync(new
                {
                    jsonrpc = "2.0",
                    id = newSessionId,
                    method = "session/new",
                    @params = new
                    {
                        cwd = context.Session.Cwd,
                        mcpServers = Array.Empty<object>(),
                    },
                });

                JsonElement sessionRes = await WaitForResponseAsync(stdout, stdin, newSessionId, context, sink, startedTools, ct);
                acpSessionId = sessionRes.TryGetProperty("sessionId", out JsonElement sidEl) && sidEl.ValueKind == JsonValueKind.String
                    ? sidEl.GetString()!
                    : Guid.NewGuid().ToString("N");
                context.OnEngineSessionId(acpSessionId);
            }

            // 3. ACP session/prompt
            int promptId = nextId++;
            context.OnProviderTurnId(acpSessionId);
            await WriteRpcAsync(new
            {
                jsonrpc = "2.0",
                id = promptId,
                method = "session/prompt",
                @params = new
                {
                    sessionId = acpSessionId,
                    prompt = new object[]
                    {
                        new { type = "text", text = context.Prompt },
                    },
                },
            });

            await WaitForResponseAsync(stdout, stdin, promptId, context, sink, startedTools, ct);
        }
        finally
        {
            _runningProcesses.TryRemove(context.Session.Id, out _);
            TryKill(process);
        }
    }
    /// <summary>
    /// Performs the InterruptAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default)
    {
        if (_runningProcesses.TryGetValue(session.Id, out Process? proc))
            TryKill(proc);
        return Task.CompletedTask;
    }
    /// <summary>
    /// Gets, sets, or exposes the ct member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);
    /// <summary>
    /// Performs the FindSavedSessionAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default)
        => Task.FromResult<SavedSessionInfoDto?>(null);
    /// <summary>
    /// Performs the DisposeAsync operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        foreach (Process proc in _runningProcesses.Values)
            TryKill(proc);
        _runningProcesses.Clear();
        return ValueTask.CompletedTask;
    }

    private async Task<JsonElement> WaitForResponseAsync(
        StreamReader stdout,
        StreamWriter stdin,
        int expectedId,
        ProviderTurnContext context,
        ITurnEventSink sink,
        HashSet<string> startedTools,
        CancellationToken ct,
        bool suppressSessionUpdates = false)
    {
        while (!ct.IsCancellationRequested)
        {
            string? line = await stdout.ReadLineAsync(ct);
            if (line is null)
                throw new InvalidOperationException($"ACP agent '{config.Name}' closed stdout unexpectedly.");
            if (string.IsNullOrWhiteSpace(line)) continue;

            using JsonDocument doc = JsonDocument.Parse(line);
            JsonElement root = doc.RootElement;

            // Server-initiated notification or request (has "method")
            if (root.TryGetProperty("method", out JsonElement methodEl) && methodEl.ValueKind == JsonValueKind.String)
            {
                string method = methodEl.GetString()!;
                JsonElement @params = root.TryGetProperty("params", out JsonElement pEl) ? pEl : default;

                if (method == "session/update")
                {
                    if (!suppressSessionUpdates)
                        EmitSessionUpdate(@params, context, sink, startedTools);
                }
                else if (method == "session/request_permission" && root.TryGetProperty("id", out JsonElement reqId))
                {
                    await HandlePermissionRequestAsync(stdin, reqId.Clone(), @params, context, ct);
                }
                else if (root.TryGetProperty("id", out JsonElement unhandledReqId))
                {
                    // Reply with Method Not Found so the ACP agent never blocks forever waiting for a response.
                    object errResponse = new
                    {
                        jsonrpc = "2.0",
                        id = unhandledReqId.Clone(),
                        error = new
                        {
                            code = -32601,
                            message = $"Client does not support method '{method}'.",
                        },
                    };
                    await stdin.WriteLineAsync(JsonSerializer.Serialize(errResponse));
                    await stdin.FlushAsync();
                }
                continue;
            }

            // Response matching expectedId
            if (root.TryGetProperty("id", out JsonElement idEl) && idEl.TryGetInt32(out int id) && id == expectedId)
            {
                if (root.TryGetProperty("error", out JsonElement errEl))
                {
                    string msg = errEl.TryGetProperty("message", out JsonElement mEl)
                        ? mEl.GetString() ?? errEl.GetRawText()
                        : errEl.GetRawText();
                    throw new AcpRpcException($"ACP '{config.Name}' error: {msg}");
                }

                return root.TryGetProperty("result", out JsonElement resEl) ? resEl.Clone() : default;
            }
        }

        throw new OperationCanceledException(ct);
    }

    private static bool SupportsLoadSession(JsonElement initResult)
    {
        return initResult.ValueKind == JsonValueKind.Object
            && initResult.TryGetProperty("agentCapabilities", out JsonElement capsEl)
            && capsEl.ValueKind == JsonValueKind.Object
            && capsEl.TryGetProperty("loadSession", out JsonElement loadEl)
            && loadEl.ValueKind == JsonValueKind.True;
    }

    private sealed class AcpRpcException(string message) : InvalidOperationException(message);

    private void EmitSessionUpdate(
        JsonElement @params,
        ProviderTurnContext context,
        ITurnEventSink sink,
        HashSet<string> startedTools)
    {
        JsonElement update = @params.TryGetProperty("update", out JsonElement uEl) ? uEl : @params;
        string? kind = update.TryGetProperty("sessionUpdate", out JsonElement suEl) ? suEl.GetString()
            : update.TryGetProperty("type", out JsonElement tEl) ? tEl.GetString()
            : null;

        DateTimeOffset now = DateTimeOffset.UtcNow;

        if (kind is "agent_message_chunk" or "text_delta")
        {
            string? text = null;
            if (update.TryGetProperty("content", out JsonElement cEl))
            {
                if (cEl.ValueKind == JsonValueKind.String)
                    text = cEl.GetString();
                else if (cEl.ValueKind == JsonValueKind.Object && cEl.TryGetProperty("text", out JsonElement txtEl))
                    text = txtEl.GetString();
            }
            else if (update.TryGetProperty("text", out JsonElement directTxt))
            {
                text = directTxt.GetString();
            }

            if (!string.IsNullOrEmpty(text))
                sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, text, now));
        }
        else if (kind is "usage_update" or "usage")
        {
            if (AcpUsageParser.TryParse(update) is { } usage)
            {
                sink.Publish(new TurnUsageEvent(context.Session.Id, context.TurnId, usage, now));
            }
        }
        else if (kind is "tool_call" or "tool_call_update")
        {
            string toolId = update.TryGetProperty("toolCallId", out JsonElement tidEl) ? tidEl.GetString() ?? "tool" : "tool";
            string title = update.TryGetProperty("title", out JsonElement titleEl) ? titleEl.GetString() ?? "Tool" : "Tool";
            string status = update.TryGetProperty("status", out JsonElement stEl) ? stEl.GetString() ?? "in_progress" : "in_progress";

            if (status is "completed" or "failed")
            {
                startedTools.Remove(toolId);
                sink.Publish(new ToolCompletedEvent(
                    context.Session.Id, context.TurnId, toolId, status == "failed", title, null, null, null, now));
            }
            else if (startedTools.Add(toolId))
            {
                sink.Publish(new ToolStartedEvent(
                    context.Session.Id, context.TurnId, toolId, title, title, null, now));
            }
        }
    }

    private async Task HandlePermissionRequestAsync(
        StreamWriter stdin,
        JsonElement requestId,
        JsonElement @params,
        ProviderTurnContext context,
        CancellationToken ct)
    {
        string toolName = @params.TryGetProperty("toolCall", out JsonElement tc) &&
                          tc.TryGetProperty("title", out JsonElement titleEl)
            ? titleEl.GetString() ?? "ACP Tool"
            : "ACP Tool";

        ApprovalDecision decision = await approvals.RequestApprovalAsync(
            new ApprovalRequestContext(
                config.Name,
                context.Session.Cwd,
                toolName,
                @params.Clone(),
                context.Session.Id,
                context.TurnId,
                context.Session.EngineSessionId,
                context.Session.Label),
            ct);

        object outcome;
        if (decision == ApprovalDecision.Allow)
        {
            string optionId = ResolvePermissionOptionId(@params, allow: true) ?? "allow_once";
            outcome = new { outcome = "selected", optionId };
        }
        else
        {
            string? rejectOptionId = ResolvePermissionOptionId(@params, allow: false);
            outcome = rejectOptionId is not null
                ? new { outcome = "selected", optionId = rejectOptionId }
                : new { outcome = "cancelled" };
        }

        object response = new
        {
            jsonrpc = "2.0",
            id = requestId,
            result = new { outcome },
        };

        await stdin.WriteLineAsync(JsonSerializer.Serialize(response));
        await stdin.FlushAsync();
    }

    private static string? ResolvePermissionOptionId(JsonElement @params, bool allow)
    {
        if (@params.ValueKind != JsonValueKind.Object ||
            !@params.TryGetProperty("options", out JsonElement optionsEl) ||
            optionsEl.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        string[] preferredKinds = allow
            ? ["allow_once", "allow_always"]
            : ["reject_once", "reject_always"];

        foreach (string preferredKind in preferredKinds)
        {
            foreach (JsonElement opt in optionsEl.EnumerateArray())
            {
                if (opt.ValueKind != JsonValueKind.Object) continue;
                string? kind = opt.TryGetProperty("kind", out JsonElement kEl) && kEl.ValueKind == JsonValueKind.String
                    ? kEl.GetString()
                    : null;
                string? optionId = opt.TryGetProperty("optionId", out JsonElement idEl) && idEl.ValueKind == JsonValueKind.String
                    ? idEl.GetString()
                    : null;
                if (string.Equals(kind, preferredKind, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(optionId))
                {
                    return optionId;
                }
            }
        }

        return null;
    }

    private static async Task DrainStderrAsync(StreamReader stderr, ProviderTurnContext context, ITurnEventSink sink)
    {
        try
        {
            while (await stderr.ReadLineAsync() is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                    Log.Debug($"[ACP stderr] {line}");
            }
        }
        catch { }
    }

    private static void TryKill(Process proc)
    {
        try
        {
            if (!proc.HasExited) proc.Kill(entireProcessTree: true);
        }
        catch { }
    }
}
