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

    public string Name => config.Name;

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

            await WaitForResponseAsync(stdout, stdin, initId, context, sink, ct);

            // 2. ACP session/new (or reuse existing engineSessionId)
            string acpSessionId;
            if (!string.IsNullOrWhiteSpace(context.Session.EngineSessionId))
            {
                acpSessionId = context.Session.EngineSessionId;
            }
            else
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

                JsonElement sessionRes = await WaitForResponseAsync(stdout, stdin, newSessionId, context, sink, ct);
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

            await WaitForResponseAsync(stdout, stdin, promptId, context, sink, ct);
        }
        finally
        {
            _runningProcesses.TryRemove(context.Session.Id, out _);
            TryKill(process);
        }
    }

    public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default)
    {
        if (_runningProcesses.TryGetValue(session.Id, out Process? proc))
            TryKill(proc);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);

    public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default)
        => Task.FromResult<SavedSessionInfoDto?>(null);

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
        CancellationToken ct)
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
                    EmitSessionUpdate(@params, context, sink);
                }
                else if (method == "session/request_permission" && root.TryGetProperty("id", out JsonElement reqId))
                {
                    await HandlePermissionRequestAsync(stdin, reqId.Clone(), @params, context, ct);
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
                    throw new InvalidOperationException($"ACP '{config.Name}' error: {msg}");
                }

                return root.TryGetProperty("result", out JsonElement resEl) ? resEl.Clone() : default;
            }
        }

        throw new OperationCanceledException(ct);
    }

    private void EmitSessionUpdate(JsonElement @params, ProviderTurnContext context, ITurnEventSink sink)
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
        else if (kind is "tool_call" or "tool_call_update")
        {
            string toolId = update.TryGetProperty("toolCallId", out JsonElement tidEl) ? tidEl.GetString() ?? "tool" : "tool";
            string title = update.TryGetProperty("title", out JsonElement titleEl) ? titleEl.GetString() ?? "Tool" : "Tool";
            string status = update.TryGetProperty("status", out JsonElement stEl) ? stEl.GetString() ?? "in_progress" : "in_progress";

            if (status is "completed" or "failed")
            {
                sink.Publish(new ToolCompletedEvent(
                    context.Session.Id, context.TurnId, toolId, status == "failed", title, null, null, null, now));
            }
            else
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

        object response = new
        {
            jsonrpc = "2.0",
            id = requestId,
            result = new
            {
                outcome = decision == ApprovalDecision.Allow
                    ? (object)new { outcome = "selected", optionId = "allow_once" }
                    : new { outcome = "cancelled" },
            },
        };

        await stdin.WriteLineAsync(JsonSerializer.Serialize(response));
        await stdin.FlushAsync();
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
