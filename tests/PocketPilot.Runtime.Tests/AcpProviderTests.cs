using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Providers.Acp;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Represents the AcpProviderTests type in PocketPilot.
/// It groups related behavior and data used by the application.
/// </summary>
public sealed class AcpProviderTests : IDisposable
{
    private readonly string _tempDir;
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
    /// </summary>
    public AcpProviderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pp-acp-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }
    /// <summary>
    /// Performs the Dispose operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
    /// <summary>
    /// Performs the RunTurn_WhenAgentDoesNotSupportLoadSession_CreatesNewSessionInsteadOfSessionNotFound operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task RunTurn_WhenAgentDoesNotSupportLoadSession_CreatesNewSessionInsteadOfSessionNotFound()
    {
        string mockScript = WriteMockAcpScript(supportsLoadSession: false, loadSessionSucceeds: false);
        using SqliteSessionStore store = new(Path.Combine(_tempDir, ".data"));
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);

        WorkspaceDto ws = store.EnsureWorkspace(_tempDir);
        SessionDto session = store.CreateSession(
            ws.Id,
            "antigravity",
            _tempDir,
            engineSessionId: "stale-session-id-from-previous-process",
            title: "Test");

        await using AcpProvider provider = new(
            new AcpProviderConfig("antigravity", "node", [mockScript]),
            approvals);

        string? updatedEngineSessionId = null;
        CapturingSink sink = new();
        ProviderTurnContext ctx = new()
        {
            Session = session,
            TurnId = "t-2",
            Prompt = "hello turn 2",
            OnEngineSessionId = id => updatedEngineSessionId = id,
            OnProviderTurnId = _ => { },
            IsStopRequested = () => false,
        };

        await provider.RunTurnAsync(ctx, sink, CancellationToken.None);

        Assert.Equal("new-session-42", updatedEngineSessionId);
        Assert.Equal("reply:new-session-42:hello turn 2", sink.CombinedText);
    }
    /// <summary>
    /// Performs the RunTurn_WhenAgentSupportsLoadSession_LoadsExistingSessionAndSuppressesReplay operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task RunTurn_WhenAgentSupportsLoadSession_LoadsExistingSessionAndSuppressesReplay()
    {
        string mockScript = WriteMockAcpScript(supportsLoadSession: true, loadSessionSucceeds: true);
        using SqliteSessionStore store = new(Path.Combine(_tempDir, ".data"));
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);

        WorkspaceDto ws = store.EnsureWorkspace(_tempDir);
        SessionDto session = store.CreateSession(
            ws.Id,
            "antigravity",
            _tempDir,
            engineSessionId: "existing-session-99",
            title: "Test Load");

        await using AcpProvider provider = new(
            new AcpProviderConfig("antigravity", "node", [mockScript]),
            approvals);

        string? updatedEngineSessionId = null;
        CapturingSink sink = new();
        ProviderTurnContext ctx = new()
        {
            Session = session,
            TurnId = "t-2",
            Prompt = "continue work",
            OnEngineSessionId = id => updatedEngineSessionId = id,
            OnProviderTurnId = _ => { },
            IsStopRequested = () => false,
        };

        await provider.RunTurnAsync(ctx, sink, CancellationToken.None);

        Assert.Null(updatedEngineSessionId);
        Assert.Equal("reply:existing-session-99:continue work", sink.CombinedText);
    }
    /// <summary>
    /// Performs the RunTurn_WhenLoadSessionReturnsNotFound_FallsBackToSessionNew operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task RunTurn_WhenLoadSessionReturnsNotFound_FallsBackToSessionNew()
    {
        string mockScript = WriteMockAcpScript(supportsLoadSession: true, loadSessionSucceeds: false);
        using SqliteSessionStore store = new(Path.Combine(_tempDir, ".data"));
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);

        WorkspaceDto ws = store.EnsureWorkspace(_tempDir);
        SessionDto session = store.CreateSession(
            ws.Id,
            "antigravity",
            _tempDir,
            engineSessionId: "missing-session-id",
            title: "Test Fallback");

        await using AcpProvider provider = new(
            new AcpProviderConfig("antigravity", "node", [mockScript]),
            approvals);

        string? updatedEngineSessionId = null;
        CapturingSink sink = new();
        ProviderTurnContext ctx = new()
        {
            Session = session,
            TurnId = "t-2",
            Prompt = "recover",
            OnEngineSessionId = id => updatedEngineSessionId = id,
            OnProviderTurnId = _ => { },
            IsStopRequested = () => false,
        };

        await provider.RunTurnAsync(ctx, sink, CancellationToken.None);

        Assert.Equal("new-session-42", updatedEngineSessionId);
        Assert.Equal("reply:new-session-42:recover", sink.CombinedText);
    }
    /// <summary>
    /// Performs the RunTurn_DeduplicatesToolUpdates_ResolvesPermissionOptionId_AndRepliesToUnhandledRequests operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task RunTurn_DeduplicatesToolUpdates_ResolvesPermissionOptionId_AndRepliesToUnhandledRequests()
    {
        string scriptPath = Path.Combine(_tempDir, $"mock-acp-tools-{Guid.NewGuid():N}.cjs");
        string js = """
            const readline = require('readline');
            const rl = readline.createInterface({ input: process.stdin, crlfDelay: Infinity });
            const send = (obj) => process.stdout.write(JSON.stringify(obj) + '\n');
            let promptId = null;
            let selectedOption = null;
            let gotMethodNotFound = false;

            rl.on('line', (line) => {
              if (!line.trim()) return;
              const msg = JSON.parse(line);
              if (msg.method === 'initialize') {
                send({ jsonrpc: '2.0', id: msg.id, result: { protocolVersion: 1, agentCapabilities: { loadSession: false } } });
              } else if (msg.method === 'session/new') {
                send({ jsonrpc: '2.0', id: msg.id, result: { sessionId: 'tool-sess-1' } });
              } else if (msg.method === 'session/prompt') {
                promptId = msg.id;
                for (let i = 0; i < 4; i++) {
                  send({
                    jsonrpc: '2.0',
                    method: 'session/update',
                    params: {
                      sessionId: 'tool-sess-1',
                      update: { sessionUpdate: 'tool_call_update', toolCallId: 'tc-1', title: 'git status', status: 'in_progress' }
                    }
                  });
                }
                send({
                  jsonrpc: '2.0',
                  id: 901,
                  method: 'session/request_permission',
                  params: {
                    sessionId: 'tool-sess-1',
                    toolCall: { toolCallId: 'tc-1', title: 'git status' },
                    options: [
                      { optionId: 'custom_allow_id', name: 'Allow once', kind: 'allow_once' },
                      { optionId: 'custom_reject_id', name: 'Reject', kind: 'reject_once' }
                    ]
                  }
                });
              } else if (msg.id === 901) {
                selectedOption = msg.result?.outcome?.optionId ?? null;
                send({ jsonrpc: '2.0', id: 902, method: 'terminal/create', params: {} });
              } else if (msg.id === 902) {
                gotMethodNotFound = msg.error?.code === -32601;
                send({
                  jsonrpc: '2.0',
                  method: 'session/update',
                  params: {
                    sessionId: 'tool-sess-1',
                    update: { sessionUpdate: 'tool_call_update', toolCallId: 'tc-1', title: 'git status', status: 'completed' }
                  }
                });
                send({
                  jsonrpc: '2.0',
                  method: 'session/update',
                  params: {
                    sessionId: 'tool-sess-1',
                    update: { sessionUpdate: 'agent_message_chunk', content: { type: 'text', text: `opt=${selectedOption};mnf=${gotMethodNotFound}` } }
                  }
                });
                send({ jsonrpc: '2.0', id: promptId, result: { stopReason: 'end_turn' } });
              }
            });
            """;
        File.WriteAllText(scriptPath, js);

        using SqliteSessionStore store = new(Path.Combine(_tempDir, ".data"));
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);

        WorkspaceDto ws = store.EnsureWorkspace(_tempDir);
        SessionDto session = store.CreateSession(
            ws.Id,
            "antigravity",
            _tempDir,
            title: "Tool Test",
            permissionMode: PermissionMode.FullAccess);
        TurnDto turn = store.CreateTurn(session.Id, "run git status");

        await using AcpProvider provider = new(
            new AcpProviderConfig("antigravity", "node", [scriptPath]),
            approvals);

        CapturingSink sink = new();
        ProviderTurnContext ctx = new()
        {
            Session = session,
            TurnId = turn.Id,
            Prompt = "run git status",
            OnEngineSessionId = _ => { },
            OnProviderTurnId = _ => { },
            IsStopRequested = () => false,
        };

        await provider.RunTurnAsync(ctx, sink, CancellationToken.None);

        Assert.Single(sink.Events.OfType<ToolStartedEvent>());
        Assert.Single(sink.Events.OfType<ToolCompletedEvent>());
        Assert.Equal("opt=custom_allow_id;mnf=true", sink.CombinedText);
    }

    private string WriteMockAcpScript(bool supportsLoadSession, bool loadSessionSucceeds)
    {
        string scriptPath = Path.Combine(_tempDir, $"mock-acp-{Guid.NewGuid():N}.cjs");
        string js = $$"""
            const readline = require('readline');
            const rl = readline.createInterface({ input: process.stdin, crlfDelay: Infinity });
            const activeSessions = new Set();
            const send = (obj) => process.stdout.write(JSON.stringify(obj) + '\n');

            rl.on('line', (line) => {
              if (!line.trim()) return;
              const msg = JSON.parse(line);
              if (msg.method === 'initialize') {
                send({
                  jsonrpc: '2.0',
                  id: msg.id,
                  result: {
                    protocolVersion: 1,
                    agentCapabilities: { loadSession: {{(supportsLoadSession ? "true" : "false")}} }
                  }
                });
              } else if (msg.method === 'session/load') {
                const sid = msg.params.sessionId;
                if ({{(loadSessionSucceeds ? "true" : "false")}}) {
                  activeSessions.add(sid);
                  send({
                    jsonrpc: '2.0',
                    method: 'session/update',
                    params: {
                      sessionId: sid,
                      update: { sessionUpdate: 'agent_message_chunk', content: { type: 'text', text: 'REPLAYED_HISTORY_SHOULD_NOT_APPEAR' } }
                    }
                  });
                  send({ jsonrpc: '2.0', id: msg.id, result: {} });
                } else {
                  send({
                    jsonrpc: '2.0',
                    id: msg.id,
                    error: { code: -32602, message: `Session not found: ${sid}` }
                  });
                }
              } else if (msg.method === 'session/new') {
                const sid = 'new-session-42';
                activeSessions.add(sid);
                send({ jsonrpc: '2.0', id: msg.id, result: { sessionId: sid } });
              } else if (msg.method === 'session/prompt') {
                const sid = msg.params.sessionId;
                if (!activeSessions.has(sid)) {
                  send({
                    jsonrpc: '2.0',
                    id: msg.id,
                    error: { code: -32602, message: `Session not found: ${sid}` }
                  });
                  return;
                }
                const promptText = msg.params.prompt[0].text;
                send({
                  jsonrpc: '2.0',
                  method: 'session/update',
                  params: {
                    sessionId: sid,
                    update: { sessionUpdate: 'agent_message_chunk', content: { type: 'text', text: `reply:${sid}:${promptText}` } }
                  }
                });
                send({ jsonrpc: '2.0', id: msg.id, result: { stopReason: 'end_turn' } });
              }
            });
            """;
        File.WriteAllText(scriptPath, js);
        return scriptPath;
    }
    /// <summary>
    /// Performs the AcpUsageParser_MapsUsageUpdateFields operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void AcpUsageParser_MapsUsageUpdateFields()
    {
        JsonElement update = JsonDocument.Parse("""
        {"sessionUpdate":"usage_update","used":1200,"size":200000,
         "inputTokens":10,"outputTokens":5,"model":"acp-model"}
        """).RootElement.Clone();
        TurnUsageDto? usage = AcpUsageParser.TryParse(update);
        Assert.NotNull(usage);
        Assert.Equal(1200, usage!.ContextUsedTokens);
        Assert.Equal(200000, usage.ContextWindowTokens);
        Assert.Equal(10, usage.InputTokens);
        Assert.Equal(5, usage.OutputTokens);
        Assert.Equal("acp-model", usage.Model);
        Assert.Null(usage.CostUsd);
    }
    /// <summary>
    /// Performs the AcpUsageParser_IgnoresUnrelatedOrMalformedUpdates operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void AcpUsageParser_IgnoresUnrelatedOrMalformedUpdates()
    {
        Assert.Null(AcpUsageParser.TryParse(
            JsonDocument.Parse("""{"sessionUpdate":"agent_message_chunk","used":"x"}""").RootElement.Clone()));
        Assert.Null(AcpUsageParser.TryParse(
            JsonDocument.Parse("""{"sessionUpdate":"usage_update"}""").RootElement.Clone()));
    }

    private sealed class CapturingSink : ITurnEventSink
    {
        /// <summary>
        /// Gets, sets, or exposes the get member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public List<RuntimeEvent> Events { get; } = [];
        /// <summary>
        /// Gets, sets, or exposes the e member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public string CombinedText => string.Concat(Events.OfType<TextDeltaEvent>().Select(e => e.Delta));
        /// <summary>
        /// Performs the Publish operation.
        /// It exposes this behavior to callers of the containing type.
        /// </summary>
        public void Publish(RuntimeEvent ev) => Events.Add(ev);
    }
}
