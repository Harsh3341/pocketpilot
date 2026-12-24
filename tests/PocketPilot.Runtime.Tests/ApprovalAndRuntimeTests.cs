using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class ApprovalAndRuntimeTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "pp-rt-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _projectDir;

    public ApprovalAndRuntimeTests()
    {
        Directory.CreateDirectory(_tempDir);
        _projectDir = Path.Combine(_tempDir, "repo-beta");
        Directory.CreateDirectory(_projectDir);
    }

    private sealed class FakeAgentProvider : IAgentProvider
    {
        public string Name => "claude";

        public async Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            context.OnEngineSessionId("fake-engine-session-1");
            sink.Publish(new ToolStartedEvent(context.Session.Id, context.TurnId, "tool-1", "Bash", "$ echo hi", "echo hi", DateTimeOffset.UtcNow));
            await Task.Delay(20, ct);
            sink.Publish(new ToolCompletedEvent(context.Session.Id, context.TurnId, "tool-1", false, "done", "hi", 0, 20, DateTimeOffset.UtcNow));
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "Hello ", DateTimeOffset.UtcNow));
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "world!", DateTimeOffset.UtcNow));
        }

        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);

        public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default)
            => Task.FromResult<SavedSessionInfoDto?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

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

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
