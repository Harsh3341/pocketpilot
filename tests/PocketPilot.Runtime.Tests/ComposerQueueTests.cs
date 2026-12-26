using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Represents the ComposerQueueTests type in PocketPilot.
/// It groups related behavior and data used by the application.
/// </summary>
public sealed class ComposerQueueTests : IDisposable
{
    private sealed class ControlledProvider(string name = "mock") : IAgentProvider, IAgentModelCatalog
    {
        /// <summary>
        /// Gets, sets, or exposes the Name member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public string Name => name;
        /// <summary>
        /// Gets, sets, or exposes the get member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public TaskCompletionSource FirstTurnGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>
        /// Gets, sets, or exposes the get member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public List<string> ExecutedPrompts { get; } = [];
        /// <summary>
        /// Gets, sets, or exposes the get member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public TaskCompletionSource SecondTurnDone { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>
        /// Gets, sets, or exposes the set member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public TurnModelOptionsDto? SecondTurnOptions { get; private set; }
        /// <summary>
        /// Gets, sets, or exposes the ct member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public Task<IReadOnlyList<ProviderModelDto>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ProviderModelDto>>([new("test-model", "Test Model", ["high"])]);
        /// <summary>
        /// Performs the RunTurnAsync operation.
        /// It exposes this behavior to callers of the containing type.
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

    private readonly string _tempDir;
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
    /// </summary>
    public ComposerQueueTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pp-queue-test-{Guid.NewGuid():N}");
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
    /// Performs the EnqueueTurn_QueuesWhileRunning_AndAutoRunsNextOnCompletion operation.
    /// It exposes this behavior to callers of the containing type.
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
    /// Performs the ForkAndClearSessionContext_WorkCorrectly operation.
    /// It exposes this behavior to callers of the containing type.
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
