using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class ComposerQueueTests : IDisposable
{
    private sealed class ControlledProvider : IAgentProvider, IAgentModelCatalog
    {
        public string Name => "mock";
        public TaskCompletionSource FirstTurnGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> ExecutedPrompts { get; } = [];
        public TaskCompletionSource SecondTurnDone { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TurnModelOptionsDto? SecondTurnOptions { get; private set; }

        public Task<IReadOnlyList<ProviderModelDto>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ProviderModelDto>>([new("test-model", "Test Model", ["high"])]);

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

        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);

        public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default)
            => Task.FromResult<SavedSessionInfoDto?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private readonly string _tempDir;

    public ComposerQueueTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pp-queue-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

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
}
