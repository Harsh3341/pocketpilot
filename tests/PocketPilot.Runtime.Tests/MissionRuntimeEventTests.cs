using PocketPilot.Core;
using PocketPilot.Contracts;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionRuntimeEventTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pp-mission-runtime-events-" + Guid.NewGuid().ToString("N"));
    private readonly string _workspace;

    public MissionRuntimeEventTests()
    {
        _workspace = Path.Combine(_directory, "workspace");
        Directory.CreateDirectory(_workspace);
    }

    private sealed class CompletingProvider : IAgentProvider
    {
        public string Name => "mock";

        public Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "Done.", DateTimeOffset.UtcNow));
            return Task.CompletedTask;
        }

        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);
        public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default) => Task.FromResult<SavedSessionInfoDto?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task MissionLifecycle_PersistsOrderedEventsWithTaskReferences()
    {
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = _directory };
        using SqliteSessionStore store = new(_directory);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new CompletingProvider()]);

        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(_workspace, "Build the feature"));
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Implement", "worker"));
        await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, task.Id, "mock", UseWorktree: false));

        MissionDto? current = null;
        for (int index = 0; index < 100; index++)
        {
            current = await runtime.GetMissionAsync(mission.Id);
            if (current!.Status == "Completed" && current.Events.Count == 4) break;
            await Task.Delay(20);
        }

        Assert.Equal("Completed", current!.Status);
        Assert.Equal(new[] { "MissionCreated", "TaskAdded", "TaskStarted", "TaskCompleted" }, current.Events.Select(item => item.Kind));
        Assert.Equal(new long[] { 1, 2, 3, 4 }, current.Events.Select(item => item.Sequence));
        Assert.Equal(task.Id, current.Events[1].TaskId);
        Assert.Equal(task.Id, current.Events[2].TaskId);
        Assert.Equal(task.Id, current.Events[3].TaskId);

        MissionEventBatchDto catchUp = await runtime.GetMissionEventsAfterAsync(mission.Id, 2);
        Assert.False(catchUp.RequiresSnapshot);
        Assert.Equal(4, catchUp.LatestSequence);
        Assert.Equal(new long[] { 3, 4 }, catchUp.Events.Select(item => item.Sequence));
        MissionEventBatchDto alreadyCurrent = await runtime.GetMissionEventsAfterAsync(mission.Id, catchUp.LatestSequence);
        Assert.Empty(alreadyCurrent.Events);
        MissionEventBatchDto invalidCursor = await runtime.GetMissionEventsAfterAsync(mission.Id, catchUp.LatestSequence + 1);
        Assert.True(invalidCursor.RequiresSnapshot);
        Assert.Empty(invalidCursor.Events);
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch { }
    }
}
