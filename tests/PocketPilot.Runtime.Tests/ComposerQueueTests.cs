using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Covers queued turns and conversation context handoff behavior.
/// Tests verify queued turns start after the active turn and that fork, clear, and provider-switch operations preserve intended context.
/// This guards sequencing and context retention when users continue or redirect work.
/// </summary>
public sealed class ComposerQueueTests : IDisposable
{
    private sealed class ControlledProvider(string name = "mock") : IAgentProvider, IAgentModelCatalog
    {
        /// <summary>
        /// Returns the provider identifier used by the runtime when routing this fixture.
        /// </summary>
        public string Name => name;
        /// <summary>
        /// Provides the FirstTurnGate fixture behavior required by the surrounding tests.
        /// </summary>
        public TaskCompletionSource FirstTurnGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>
        /// Provides the ExecutedPrompts fixture behavior required by the surrounding tests.
        /// </summary>
        public List<string> ExecutedPrompts { get; } = [];
        /// <summary>
        /// Provides the SecondTurnDone fixture behavior required by the surrounding tests.
        /// </summary>
        public TaskCompletionSource SecondTurnDone { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>
        /// Provides the SecondTurnOptions fixture behavior required by the surrounding tests.
        /// </summary>
        public TurnModelOptionsDto? SecondTurnOptions { get; private set; }
        /// <summary>
        /// Provides the ListModelsAsync fixture behavior required by the surrounding tests.
        /// </summary>
        public Task<IReadOnlyList<ProviderModelDto>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ProviderModelDto>>([new("test-model", "Test Model", ["high"])]);
        /// <summary>
        /// Verifies RunTurnAsync.
        /// </summary>
        public async Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            lock (ExecutedPrompts) ExecutedPrompts.Add(context.Prompt);
            context.OnEngineSessionId("eng-12345678");
            if (context.Prompt == "first")
            {
                await FirstTurnGate.Task.WaitAsync(ct);
            }
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, $"reply:{context.Prompt}", DateTimeOffset.UtcNow));
            if (context.Prompt == "second")
            {
                SecondTurnOptions = context.ModelOptions;
                SecondTurnDone.TrySetResult();
            }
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

    private readonly string _tempDir;
    /// <summary>
    /// Creates a temporary data directory for composer queue and handoff tests.
    /// The matching dispose method removes saved session context after each test.
    /// </summary>
    public ComposerQueueTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pp-queue-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }
    /// <summary>
    /// Releases the temporary files and resources owned by this test fixture.
    /// </summary>
    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
    /// <summary>
    /// Verifies EnqueueTurn QueuesWhileRunning AndAutoRunsNextOnCompletion.
    /// </summary>
    [Fact]
    public async Task EnqueueTurn_QueuesWhileRunning_AndAutoRunsNextOnCompletion()
    {
        AppConfig config = new() { AllowedRoots = [_tempDir], DataDir = Path.Combine(_tempDir, ".data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        ControlledProvider provider = new();

        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [provider]);
        SessionDto session = await runtime.CreateSessionAsync(new CreateSessionRequest("mock", _tempDir, Title: "QueueTest"));

        await runtime.StartTurnAsync(new StartTurnRequest(session.Id, "first"));

        TurnModelOptionsDto options = new("test-model", "high");
        QueuedTurnDto? q1 = await runtime.EnqueueTurnAsync(session.Id, "second", FollowUpMode.Queue, modelOptions: options);
        QueuedTurnDto? q2 = await runtime.EnqueueTurnAsync(session.Id, "to-cancel", FollowUpMode.Queue);
        Assert.NotNull(q1);
        Assert.Equal(options, q1.ModelOptions);
        Assert.NotNull(q2);

        IReadOnlyList<QueuedTurnDto> queued = await runtime.ListQueuedTurnsAsync(session.Id);
        Assert.Equal(2, queued.Count);

        Assert.True(await runtime.CancelQueuedTurnAsync(session.Id, q2!.Id));
        Assert.Single(await runtime.ListQueuedTurnsAsync(session.Id));

        provider.FirstTurnGate.TrySetResult();
        await provider.SecondTurnDone.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["first", "second"], provider.ExecutedPrompts);
        Assert.Equal(options, provider.SecondTurnOptions);
        Assert.Empty(await runtime.ListQueuedTurnsAsync(session.Id));
    }
    /// <summary>
    /// Verifies ForkAndClearSessionContext WorkCorrectly.
    /// </summary>
    [Fact]
    public async Task ForkAndClearSessionContext_WorkCorrectly()
    {
        AppConfig config = new() { AllowedRoots = [_tempDir], DataDir = Path.Combine(_tempDir, ".data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        ControlledProvider provider = new();

        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [provider]);
        SessionDto original = await runtime.CreateSessionAsync(
            new CreateSessionRequest("mock", _tempDir, EngineSessionId: "eng-99999999", Title: "Main", PermissionMode: PermissionMode.AutoAcceptEdits));

        SessionDto forked = await runtime.ForkSessionAsync(original.Id);
        Assert.NotEqual(original.Id, forked.Id);
        Assert.Equal("Main (fork)", forked.Title);
        Assert.Equal("eng-99999999", forked.EngineSessionId);
        Assert.Equal(PermissionMode.AutoAcceptEdits, forked.PermissionMode);

        SessionDto cleared = await runtime.ClearSessionContextAsync(original.Id);
        Assert.Null(cleared.EngineSessionId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProviderSwitchBoundsLargeHandoffsAndPreservesShortConversations(bool longHistory)
    {
        AppConfig config = new() { AllowedRoots = [_tempDir], DataDir = Path.Combine(_tempDir, ".data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new ControlledProvider(), new ControlledProvider("replacement")]);
        SessionDto session = await runtime.CreateSessionAsync(new CreateSessionRequest("mock", _tempDir));
        TurnDto first = store.CreateTurn(session.Id, "Keep the original constraint");
        store.CompleteTurn(first.Id, TurnStatus.Completed, "Initial answer", null);

        if (longHistory)
        {
            for (int index = 0; index < 30; index++)
            {
                TurnDto old = store.CreateTurn(session.Id, $"Old message {index}");
                store.CompleteTurn(old.Id, TurnStatus.Completed, new string('x', 16_000), null);
            }
        }

        TurnDto latest = store.CreateTurn(session.Id, "Continue from the most recent question");
        string latestAnswer = longHistory ? $"Newest answer {new string('y', 8_000)}" : "Newest answer";
        store.CompleteTurn(latest.Id, TurnStatus.Completed, latestAnswer, null);

        await runtime.UpdateSessionAsync(session.Id, title: null, provider: "replacement");
        string? handoff = store.ConsumeSessionContextHandoff(session.Id);
        Assert.NotNull(handoff);
        Assert.Contains("Keep the original constraint", handoff);
        Assert.Contains("Continue from the most recent question", handoff);
        Assert.Contains("Newest answer", handoff);
        Assert.InRange(handoff.Length, 1, 24_000);

        if (longHistory)
        {
            Assert.Contains("Some earlier conversation was omitted", handoff);
            Assert.Contains("Message shortened", handoff);
            Assert.DoesNotContain("Old message 0", handoff);
            Assert.Equal(latestAnswer, store.ListTurns(session.Id, 40)[^1].AssistantText);
        }
        else
        {
            Assert.Contains("Initial answer", handoff);
            Assert.DoesNotContain("omitted", handoff);
        }
        Assert.Null(store.ConsumeSessionContextHandoff(session.Id));
    }
}
