using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Ipc;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Exercises the local IPC contract for sessions, events, approvals, usage, and workspaces.
/// Tests include one client with multiple session-filtered event subscribers to catch cross-subscription delivery errors.
/// These checks protect the runtime boundary used by the desktop IDE and CLI.
/// </summary>
public sealed class RuntimeIpcTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "pp-ipc-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _projectDir;
    /// <summary>
    /// Creates temporary runtime data and a project directory for IPC integration tests.
    /// Each test instance uses separate IPC endpoints and persisted state.
    /// </summary>
    public RuntimeIpcTests()
    {
        Directory.CreateDirectory(_tempDir);
        _projectDir = Path.Combine(_tempDir, "repo-ipc");
        Directory.CreateDirectory(_projectDir);
    }

    private sealed class ApprovalRequestingProvider(IApprovalService approvals) : IAgentProvider, IAgentModelCatalog
    {
        /// <summary>
        /// Returns the provider identifier used by the runtime when routing this fixture.
        /// </summary>
        public string Name => "claude";
        /// <summary>
        /// Provides the ModelOptions fixture behavior required by the surrounding tests.
        /// </summary>
        public TurnModelOptionsDto? ModelOptions { get; private set; }
        /// <summary>
        /// Provides the ListModelsAsync fixture behavior required by the surrounding tests.
        /// </summary>
        public Task<IReadOnlyList<ProviderModelDto>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ProviderModelDto>>([new("sonnet", "Sonnet", ["high"])]);
        /// <summary>
        /// Verifies RunTurnAsync.
        /// </summary>
        public async Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            ModelOptions = context.ModelOptions;
            ApprovalDecision decision = await approvals.RequestApprovalAsync(new ApprovalRequestContext(
                "claude",
                context.Session.Cwd,
                "Bash",
                JsonDocument.Parse("{\"command\":\"echo ok\"}").RootElement.Clone(),
                context.Session.Id,
                context.TurnId,
                context.Session.EngineSessionId,
                context.Session.Label), ct);

            sink.Publish(new TextDeltaEvent(
                context.Session.Id,
                context.TurnId,
                decision == ApprovalDecision.Allow ? "Approved and ran!" : "Denied!",
                DateTimeOffset.UtcNow));
        }
        /// <summary>
        /// Exercises InterruptAsync through the test fixture's observable contract.
        /// </summary>
        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default)
            => Task.CompletedTask;
        /// <summary>
        /// Provides the ListSavedSessionsAsync fixture behavior required by the surrounding tests.
        /// </summary>
        public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);
        /// <summary>
        /// Provides the FindSavedSessionAsync fixture behavior required by the surrounding tests.
        /// </summary>
        public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default)
            => Task.FromResult<SavedSessionInfoDto?>(null);
        /// <summary>
        /// Provides the DisposeAsync fixture value used by the surrounding integration test.
        /// </summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    /// <summary>
    /// Verifies IpcClientAndServer RoundTripsSessionsEventsAndApprovals.
    /// </summary>
    [Fact]
    public async Task IpcClientAndServer_RoundTripsSessionsEventsAndApprovals()
    {
        string endpoint = OperatingSystem.IsWindows()
            ? "pocketpilot-test-" + Guid.NewGuid().ToString("N")
            : Path.Combine(_tempDir, "test.sock");

        AppConfig config = new AppConfig
        {
            AllowedRoots = new[] { _tempDir },
            DataDir = _tempDir,
            IpcEndpoint = endpoint,
        };

        using SqliteSessionStore store = new SqliteSessionStore(_tempDir);
        RuntimeEventBus bus = new RuntimeEventBus();
        ApprovalManager approvals = new ApprovalManager(store, bus, 30);
        ApprovalRequestingProvider provider = new(approvals);
        await using PocketPilotRuntime runtime = new PocketPilotRuntime(
            config, store, bus, approvals, new IAgentProvider[] { provider });

        await using RuntimeIpcServer server = new RuntimeIpcServer(runtime, endpoint);
        await server.StartAsync();

        await using RuntimeIpcClient client = new RuntimeIpcClient(endpoint);
        RuntimeStatusDto status = await client.GetStatusAsync();
        Assert.Equal(PocketPilotRuntime.RuntimeVersion, status.Version);
        Assert.Contains("claude", status.Providers);
        ProviderModelDto model = Assert.Single(await client.ListProviderModelsAsync("claude"));
        Assert.Equal("sonnet", model.Id);
        Assert.Contains("high", model.Efforts);

        SessionDto session = await client.CreateSessionAsync(new CreateSessionRequest("claude", _projectDir));
        Assert.Equal("claude", session.Provider);

        using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        TaskCompletionSource<ApprovalRequestedEvent> approvalSeen = new();
        TaskCompletionSource<TurnCompletedEvent> turnDone = new();
        List<RuntimeEvent> received = new();

        Task subTask = Task.Run(async () =>
        {
            await foreach (RuntimeEvent ev in client.SubscribeEventsAsync(session.Id, cts.Token))
            {
                received.Add(ev);
                if (ev is ApprovalRequestedEvent req) approvalSeen.TrySetResult(req);
                if (ev is TurnCompletedEvent done)
                {
                    turnDone.TrySetResult(done);
                    break;
                }
            }
        });

        await Task.Delay(100);
        TurnModelOptionsDto modelOptions = new(model.Id, "high");
        await client.EnqueueTurnAsync(session.Id, "Run command", modelOptions: modelOptions);

        ApprovalRequestedEvent approvalEvent = await approvalSeen.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(modelOptions, provider.ModelOptions);
        DecisionResolutionResult resolution = await client.ResolveApprovalAsync(
            approvalEvent.Decision.Id, ApprovalDecision.Allow, "desktop");
        Assert.Equal(DecisionResolutionStatus.Resolved, resolution.Status);

        TurnCompletedEvent completed = await turnDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("Approved and ran!", completed.FinalText);

        IReadOnlyList<TurnDto> turns = await client.ListTurnsAsync(session.Id);
        Assert.Single(turns);
    /// <summary>
    /// Returns the provider identifier used by the runtime when routing this fixture.
    /// </summary>
    /// <summary>
    /// Verifies RunTurnAsync.
    /// </summary>
    /// <summary>
    /// Exercises InterruptAsync through the test fixture's observable contract.
    /// </summary>
        /// <summary>
        /// Provides the ListSavedSessionsAsync fixture behavior required by the surrounding tests.
        /// </summary>
        Assert.Equal("Approved and ran!", turns[0].AssistantText);

        await client.WriteFileAsync(_projectDir, "hello.txt", "phase 2 ready");
        IReadOnlyList<FileEntryDto> entries = await client.ListFilesAsync(_projectDir);
        Assert.Contains(entries, e => e.Name == "hello.txt" && !e.IsDirectory);
        FileContentDto read = await client.ReadFileAsync(_projectDir, "hello.txt");
        Assert.Equal("phase 2 ready", read.Content);

        cts.Cancel();
        try { await subTask; } catch (OperationCanceledException) { }
    }

    private sealed class UsageReportingProvider : IAgentProvider
    {
        public string Name => "claude";
        public Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            sink.Publish(new TurnUsageEvent(context.Session.Id, context.TurnId,
                new TurnUsageDto(100, 20, 50, 0, 0.25m, "m1", 170, 200000), DateTimeOffset.UtcNow));
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "done", DateTimeOffset.UtcNow));
            return Task.CompletedTask;
        }
        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default)
    /// <summary>
    /// Provides the FindSavedSessionAsync fixture behavior required by the surrounding tests.
    /// </summary>
            /// <summary>
            /// Provides the DisposeAsync fixture value used by the surrounding integration test.
            /// </summary>
            => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);
        public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default)
            => Task.FromResult<SavedSessionInfoDto?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    /// <summary>
    /// Verifies IpcClientAndServer RoundTripsUsageSessionAndWorkspace.
    /// </summary>
    [Fact]
    public async Task IpcClientAndServer_RoundTripsUsageSessionAndWorkspace()
    {
        string endpoint = OperatingSystem.IsWindows()
            ? "pocketpilot-usage-test-" + Guid.NewGuid().ToString("N")
            : Path.Combine(_tempDir, "usage.sock");
        AppConfig config = new() { AllowedRoots = [_tempDir], DataDir = _tempDir, IpcEndpoint = endpoint };
        using SqliteSessionStore store = new SqliteSessionStore(_tempDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new UsageReportingProvider()]);
        await using RuntimeIpcServer server = new(runtime, endpoint);
        await server.StartAsync();
        await using RuntimeIpcClient client = new RuntimeIpcClient(endpoint);

        SessionDto session = await client.CreateSessionAsync(new CreateSessionRequest("claude", _projectDir));
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
        TaskCompletionSource<TurnCompletedEvent> done = new();
        Task sub = Task.Run(async () =>
        {
            await foreach (RuntimeEvent ev in client.SubscribeEventsAsync(session.Id, cts.Token))
                if (ev is TurnCompletedEvent c) { done.TrySetResult(c); break; }
        });
        await Task.Delay(100);
        await client.StartTurnAsync(new StartTurnRequest(session.Id, "hi"));
        TurnCompletedEvent completed = await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await sub;

        Assert.Equal(100, completed.Usage!.InputTokens);
        SessionUsageDto? sessionUsage = await client.GetSessionUsageAsync(session.Id);
        Assert.Equal(20, sessionUsage!.Totals.OutputTokens);
        WorkspaceDto ws = (await client.ListWorkspacesAsync()).Single();
        WorkspaceUsageDto? wsUsage = await client.GetWorkspaceUsageAsync(ws.Id, 7);
        Assert.Equal(7, wsUsage!.Days);
        Assert.Equal(0.25m, wsUsage.Totals.CostUsd);
        Assert.Null(await client.GetSessionUsageAsync("does-not-exist"));
    }

    /// <summary>
    /// Verifies that separate local IPC subscribers receive events for their own sessions.
    /// </summary>
    [Fact]
    public async Task IpcClient_MultipleFilteredEventSubscribersReceiveTheirSessions()
    {
        string endpoint = OperatingSystem.IsWindows()
            ? "pocketpilot-multi-sub-test-" + Guid.NewGuid().ToString("N")
            : Path.Combine(_tempDir, "multi-sub.sock");
        AppConfig config = new() { AllowedRoots = [_tempDir], DataDir = _tempDir, IpcEndpoint = endpoint };
        using SqliteSessionStore store = new(_tempDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new UsageReportingProvider()]);
        await using RuntimeIpcServer server = new(runtime, endpoint);
        await server.StartAsync();
        await using RuntimeIpcClient client = new(endpoint);

        SessionDto sessionA = await client.CreateSessionAsync(new CreateSessionRequest("claude", _projectDir));
        SessionDto sessionB = await client.CreateSessionAsync(new CreateSessionRequest("claude", _projectDir));
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
        TaskCompletionSource<TurnCompletedEvent> doneA = new();
        TaskCompletionSource<TurnCompletedEvent> doneB = new();

        Task subA = Task.Run(async () =>
        {
            await foreach (RuntimeEvent ev in client.SubscribeEventsAsync(sessionA.Id, cts.Token))
            {
                if (ev is TurnCompletedEvent completed && completed.SessionId == sessionA.Id)
                {
                    doneA.TrySetResult(completed);
                    break;
                }
            }
        });
        await Task.Delay(100);
        Task subB = Task.Run(async () =>
        {
            await foreach (RuntimeEvent ev in client.SubscribeEventsAsync(sessionB.Id, cts.Token))
            {
                if (ev is TurnCompletedEvent completed && completed.SessionId == sessionB.Id)
                {
                    doneB.TrySetResult(completed);
                    break;
                }
            }
        });

        await Task.Delay(100);
        await client.StartTurnAsync(new StartTurnRequest(sessionA.Id, "first"));
        await client.StartTurnAsync(new StartTurnRequest(sessionB.Id, "second"));

        Assert.Equal(sessionA.Id, (await doneA.Task.WaitAsync(TimeSpan.FromSeconds(5))).SessionId);
        Assert.Equal(sessionB.Id, (await doneB.Task.WaitAsync(TimeSpan.FromSeconds(5))).SessionId);
        await Task.WhenAll(subA, subB);
    }

    /// <summary>
    /// Removes the temporary directory shared by the IPC tests.
    /// </summary>
    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
