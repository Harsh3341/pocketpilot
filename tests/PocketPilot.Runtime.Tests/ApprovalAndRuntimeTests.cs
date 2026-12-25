using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Represents the ApprovalAndRuntimeTests type in PocketPilot.
/// It groups related behavior and data used by the application.
/// </summary>
public sealed class ApprovalAndRuntimeTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "pp-rt-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _projectDir;
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
    /// </summary>
    public ApprovalAndRuntimeTests()
    {
        Directory.CreateDirectory(_tempDir);
        _projectDir = Path.Combine(_tempDir, "repo-beta");
        Directory.CreateDirectory(_projectDir);
    }

    private sealed class FakeAgentProvider : IAgentProvider
    {
        /// <summary>
        /// Gets, sets, or exposes the Name member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public string Name => "claude";
        /// <summary>
        /// Performs the RunTurnAsync operation.
        /// It exposes this behavior to callers of the containing type.
        /// </summary>
        public async Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            context.OnEngineSessionId("fake-engine-session-1");
            sink.Publish(new ToolStartedEvent(context.Session.Id, context.TurnId, "tool-1", "Bash", "$ echo hi", "echo hi", DateTimeOffset.UtcNow));
            await Task.Delay(20, ct);
            sink.Publish(new ToolCompletedEvent(context.Session.Id, context.TurnId, "tool-1", false, "done", "hi", 0, 20, DateTimeOffset.UtcNow));
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "Hello ", DateTimeOffset.UtcNow));
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "world!", DateTimeOffset.UtcNow));
        }
        /// <summary>
        /// Performs the InterruptAsync operation.
        /// It exposes this behavior to callers of the containing type.
        /// </summary>
        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default)
            => Task.CompletedTask;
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
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    /// <summary>
    /// Performs the ApprovalManager_AllowsOnlySingleResolutionAcrossConcurrentClients operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task ApprovalManager_AllowsOnlySingleResolutionAcrossConcurrentClients()
    {
        using SqliteSessionStore store = new SqliteSessionStore(_tempDir);
        RuntimeEventBus bus = new RuntimeEventBus();
        ApprovalManager manager = new ApprovalManager(store, bus, timeoutSec: 30);

        List<RuntimeEvent> observed = new();
        using CancellationTokenSource subCts = new CancellationTokenSource();
        Task subTask = Task.Run(async () =>
        {
            await foreach (RuntimeEvent ev in bus.SubscribeAsync(ct: subCts.Token))
                lock (observed) observed.Add(ev);
        });

        await Task.Delay(30);

        Task<ApprovalDecision> pendingTask = manager.RequestApprovalAsync(new ApprovalRequestContext(
            "claude",
            _projectDir,
            "Bash",
            JsonDocument.Parse("{\"command\":\"git status\"}").RootElement.Clone()));

        PendingDecisionDto decision = Assert.Single(manager.ListPending());

        Task<DecisionResolutionResult> desktopAttempt = Task.Run(() =>
            manager.ResolveApproval(decision.Id, ApprovalDecision.Allow, "desktop"));
        Task<DecisionResolutionResult> telegramAttempt = Task.Run(() =>
            manager.ResolveApproval(decision.Id, ApprovalDecision.Deny, "telegram"));

        DecisionResolutionResult[] results = await Task.WhenAll(desktopAttempt, telegramAttempt);
        ApprovalDecision finalDecision = await pendingTask;

        Assert.Equal(1, results.Count(r => r.Status == DecisionResolutionStatus.Resolved));
        Assert.Equal(1, results.Count(r => r.Status == DecisionResolutionStatus.AlreadyResolved));
        Assert.Empty(manager.ListPending());

        DecisionResolutionResult winner = results.Single(r => r.Status == DecisionResolutionStatus.Resolved);
        ApprovalDecision expected = winner.Message!.Contains("Approved") ? ApprovalDecision.Allow : ApprovalDecision.Deny;
        Assert.Equal(expected, finalDecision);

        // Stale retry after resolution must fail cleanly.
        DecisionResolutionResult stale = manager.ResolveApproval(decision.Id, ApprovalDecision.Allow, "discord");
        Assert.Equal(DecisionResolutionStatus.AlreadyResolved, stale.Status);

        await Task.Delay(50);
        subCts.Cancel();
        try { await subTask; } catch (OperationCanceledException) { }

        lock (observed)
        {
            Assert.Single(observed.OfType<ApprovalRequestedEvent>());
            Assert.Single(observed.OfType<ApprovalResolvedEvent>());
        }
    }
    /// <summary>
    /// Performs the PocketPilotRuntime_RunsTurnAndStreamsStructuredEventsToMultipleSubscribers operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task PocketPilotRuntime_RunsTurnAndStreamsStructuredEventsToMultipleSubscribers()
    {
        AppConfig config = new AppConfig
        {
            AllowedRoots = new[] { _tempDir },
            DataDir = _tempDir,
            Telegram = null,
        };

        using SqliteSessionStore store = new SqliteSessionStore(_tempDir);
        RuntimeEventBus bus = new RuntimeEventBus();
        ApprovalManager approvals = new ApprovalManager(store, bus, 30);
        await using PocketPilotRuntime runtime = new PocketPilotRuntime(
            config, store, bus, approvals, new IAgentProvider[] { new FakeAgentProvider() });

        SessionDto session = await runtime.CreateSessionAsync(new CreateSessionRequest("claude", _projectDir));

        List<RuntimeEvent> sub1Events = new();
        List<RuntimeEvent> sub2Events = new();
        using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        TaskCompletionSource completed1 = new();
        TaskCompletionSource completed2 = new();

        Task t1 = Task.Run(async () =>
        {
            await foreach (RuntimeEvent ev in runtime.SubscribeEventsAsync(session.Id, cts.Token))
            {
                sub1Events.Add(ev);
                if (ev is TurnCompletedEvent) { completed1.TrySetResult(); break; }
            }
        });
        Task t2 = Task.Run(async () =>
        {
            await foreach (RuntimeEvent ev in runtime.SubscribeEventsAsync(ct: cts.Token))
            {
                sub2Events.Add(ev);
                if (ev is TurnCompletedEvent) { completed2.TrySetResult(); break; }
            }
        });

        await Task.Delay(30);
        TurnDto turn = await runtime.StartTurnAsync(new StartTurnRequest(session.Id, "Say hello"));

        await Task.WhenAll(completed1.Task, completed2.Task).WaitAsync(TimeSpan.FromSeconds(5));
        cts.Cancel();
        await Task.WhenAll(t1, t2);

        Assert.Contains(sub1Events, e => e is TurnStartedEvent ts && ts.TurnId == turn.Id);
        Assert.Contains(sub1Events, e => e is ToolStartedEvent);
        Assert.Contains(sub1Events, e => e is ToolCompletedEvent);
        Assert.Equal("Hello world!", string.Concat(sub1Events.OfType<TextDeltaEvent>().Select(d => d.Delta)));
        Assert.Contains(sub1Events, e => e is TurnCompletedEvent tc && tc.FinalText == "Hello world!");
        Assert.Contains(sub2Events, e => e is TurnCompletedEvent);

        SessionDto? updated = await runtime.GetSessionAsync(session.Id);
        Assert.NotNull(updated);
        Assert.Equal("fake-engine-session-1", updated.EngineSessionId);
        Assert.Equal(SessionStatus.Idle, updated.Status);
    }
    /// <summary>
    /// Performs the RuntimeEvents_SerializeUsageFieldsAndPolymorphicDiscriminator operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void RuntimeEvents_SerializeUsageFieldsAndPolymorphicDiscriminator()
    {
        TurnUsageDto usage = new(100, 20, 300, 10, 0.05m, "claude-opus-5-5", 410, 200000,
            [new ModelUsageDto("claude-opus-5-5", 100, 20, 300, 10, 0.05m, 200000)]);
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        string json = JsonSerializer.Serialize<RuntimeEvent>(
            new TurnUsageEvent("s1", "t1", usage, DateTimeOffset.UtcNow), options);

        Assert.Contains("\"type\":\"turn_usage\"", json);
        Assert.Contains("\"cacheReadTokens\":300", json);
        RuntimeEvent back = JsonSerializer.Deserialize<RuntimeEvent>(json, options)!;
        TurnUsageEvent ev = Assert.IsType<TurnUsageEvent>(back);
        Assert.Equal(0.05m, ev.Usage.CostUsd);
        Assert.Equal("claude-opus-5-5", ev.Usage.Models!.Single().Model);
    }

    private sealed class UsageAgentProvider : IAgentProvider
    {
        /// <summary>
        /// Gets, sets, or exposes the Name member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public string Name => "claude";
        /// <summary>
        /// Gets, sets, or exposes the init member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public bool FailAfterUsage { get; init; }
        /// <summary>
        /// Performs the RunTurnAsync operation.
        /// It exposes this behavior to callers of the containing type.
        /// </summary>
        public async Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            sink.Publish(new TurnUsageEvent(context.Session.Id, context.TurnId,
                new TurnUsageDto(10, 2, 30, 0, 0.02m, "m1", 42, 200000), DateTimeOffset.UtcNow));
            sink.Publish(new TurnUsageEvent(context.Session.Id, context.TurnId,
                new TurnUsageDto(20, 4, 40, 0, 0.03m, "m1", 62, 200000), DateTimeOffset.UtcNow));
            await Task.Yield();
            if (FailAfterUsage) throw new InvalidOperationException("provider exploded");
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "ok", DateTimeOffset.UtcNow));
        }
        /// <summary>
        /// Performs the InterruptAsync operation.
        /// It exposes this behavior to callers of the containing type.
        /// </summary>
        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default) => Task.CompletedTask;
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
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    /// <summary>
    /// Performs the Runtime_PersistsLatestUsageAndIncludesItOnCompletedEvent operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task Runtime_PersistsLatestUsageAndIncludesItOnCompletedEvent()
    {
        AppConfig config = new() { AllowedRoots = [_tempDir], DataDir = _tempDir };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new UsageAgentProvider()]);
        SessionDto session = await runtime.CreateSessionAsync(new CreateSessionRequest("claude", _projectDir));

        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(5));
        TaskCompletionSource<TurnCompletedEvent> done = new();
        Task sub = Task.Run(async () =>
        {
            await foreach (RuntimeEvent ev in runtime.SubscribeEventsAsync(session.Id, cts.Token))
            {
                if (ev is TurnCompletedEvent c) { done.TrySetResult(c); break; }
            }
        });

        await runtime.StartTurnAsync(new StartTurnRequest(session.Id, "hi"));
        TurnCompletedEvent completed = await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await sub;

        Assert.NotNull(completed.Usage);
        Assert.Equal(20, completed.Usage!.InputTokens);
        Assert.Equal(62, completed.Usage.ContextUsedTokens);

        TurnDto stored = Assert.Single(await runtime.ListTurnsAsync(session.Id));
        Assert.Equal(0.03m, stored.Usage!.CostUsd);
        SessionUsageDto? sessionUsage = await runtime.GetSessionUsageAsync(session.Id);
        Assert.Equal(20, sessionUsage!.Totals.InputTokens);
        WorkspaceDto ws = store.ListWorkspaces().Single();
        WorkspaceUsageDto? wsUsage = await runtime.GetWorkspaceUsageAsync(ws.Id);
        Assert.Equal(1, wsUsage!.Totals.TurnCount);
    }
    /// <summary>
    /// Performs the Runtime_PersistsUsageForFailedTurnAndCarriesItOnFailedEvent operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task Runtime_PersistsUsageForFailedTurnAndCarriesItOnFailedEvent()
    {
        AppConfig config = new() { AllowedRoots = [_tempDir], DataDir = _tempDir };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new UsageAgentProvider { FailAfterUsage = true }]);
        SessionDto session = await runtime.CreateSessionAsync(new CreateSessionRequest("claude", _projectDir));

        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(5));
        TaskCompletionSource<TurnFailedEvent> failed = new();
        Task sub = Task.Run(async () =>
        {
            await foreach (RuntimeEvent ev in runtime.SubscribeEventsAsync(session.Id, cts.Token))
            {
                if (ev is TurnFailedEvent f) { failed.TrySetResult(f); break; }
            }
        });

        await runtime.StartTurnAsync(new StartTurnRequest(session.Id, "hi"));
        TurnFailedEvent failEvent = await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await sub;

        Assert.NotNull(failEvent.Usage);
        Assert.Equal(20, failEvent.Usage!.InputTokens);
        TurnDto stored = Assert.Single(await runtime.ListTurnsAsync(session.Id));
        Assert.Equal(20, stored.Usage!.InputTokens);
    }
    /// <summary>
    /// Performs the Dispose operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
