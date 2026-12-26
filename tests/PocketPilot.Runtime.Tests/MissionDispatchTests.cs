using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionDispatchTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pp-mission-dispatch-" + Guid.NewGuid().ToString("N"));
    private readonly string _workspace;

    public MissionDispatchTests()
    {
        _workspace = Path.Combine(_directory, "workspace");
        Directory.CreateDirectory(_workspace);
    }

    private sealed class RecordingProvider : IAgentProvider
    {
        public string Name => "mock";

        public Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "Task complete.", DateTimeOffset.UtcNow));
            return Task.CompletedTask;
        }

        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);

        public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default)
            => Task.FromResult<SavedSessionInfoDto?>(null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ReleasingProvider : IAgentProvider
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string Name => "release";
        public void Release() => _release.TrySetResult();
        public async Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            await _release.Task.WaitAsync(ct);
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "Task complete.", DateTimeOffset.UtcNow));
        }
        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);
        public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default) => Task.FromResult<SavedSessionInfoDto?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task StartMissionTask_CompletesAttemptAndPersistsSessionAndTurnReferences()
    {
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = _directory };
        using SqliteSessionStore store = new(_directory);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new RecordingProvider()]);

        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(_workspace, "Build the feature"));
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Implement feature", "worker"));
        MissionAttemptDto started = await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, task.Id, "mock", UseWorktree: false));

        MissionDto? updated = null;
        for (int i = 0; i < 50; i++)
        {
            updated = await runtime.GetMissionAsync(mission.Id);
            MissionTaskDto currentTask = Assert.Single(updated!.Tasks);
            if (currentTask.Status == "Completed") break;
            await Task.Delay(20);
        }

        MissionTaskDto completedTask = Assert.Single(updated!.Tasks);
        MissionAttemptDto completedAttempt = Assert.Single(completedTask.Attempts);
        Assert.Equal("Completed", completedTask.Status);
        Assert.Equal("Completed", completedAttempt.Status);
        Assert.Equal(started.Id, completedAttempt.Id);
        Assert.False(string.IsNullOrWhiteSpace(completedAttempt.SessionId));
        Assert.False(string.IsNullOrWhiteSpace(completedAttempt.TurnId));
    }

    [Fact]
    public async Task StartMissionTask_AutomaticallyStartsNextReadyDependency()
    {
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = _directory };
        using SqliteSessionStore store = new(_directory);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new RecordingProvider()]);

        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(_workspace, "Build the feature"));
        MissionTaskDto first = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Implement feature", "worker", TaskId: "implement"));
        MissionTaskDto second = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Verify feature", "tester", DependsOn: [first.Id], TaskId: "verify"));
        await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, first.Id, "mock", UseWorktree: false));

        MissionDto? updated = null;
        for (int i = 0; i < 100; i++)
        {
            updated = await runtime.GetMissionAsync(mission.Id);
            if (updated!.Status == "Completed") break;
            await Task.Delay(20);
        }

        Assert.Equal("Completed", updated!.Status);
        Assert.Equal("Completed", Assert.Single(updated.Tasks.Where(task => task.Id == first.Id)).Status);
        MissionTaskDto completedSecond = Assert.Single(updated.Tasks.Where(task => task.Id == second.Id));
        Assert.Equal("Completed", completedSecond.Status);
        Assert.Single(completedSecond.Attempts);
    }

    [Fact]
    public async Task ManualMode_DoesNotStartDependentTaskAutomatically()
    {
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = _directory };
        using SqliteSessionStore store = new(_directory);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new RecordingProvider()]);

        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(_workspace, "Build the feature", "Manual"));
        MissionTaskDto first = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Implement feature", "worker", TaskId: "implement"));
        MissionTaskDto second = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Verify feature", "tester", DependsOn: [first.Id], TaskId: "verify"));
        await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, first.Id, "mock", UseWorktree: false));

        for (int i = 0; i < 100; i++)
        {
            MissionDto? current = await runtime.GetMissionAsync(mission.Id);
            if (current!.Tasks.First(task => task.Id == first.Id).Status == "Completed") break;
            await Task.Delay(20);
        }

        MissionDto final = (await runtime.GetMissionAsync(mission.Id))!;
        Assert.Equal("Completed", final.Tasks.First(task => task.Id == first.Id).Status);
        Assert.Equal("Pending", final.Tasks.First(task => task.Id == second.Id).Status);
    }

    [Fact]
    public async Task PauseStopsAutoAdvanceAndResumeStartsNextReadyTask()
    {
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = _directory };
        using SqliteSessionStore store = new(_directory);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        ReleasingProvider provider = new();
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [provider]);
        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(_workspace, "Build the feature"));
        MissionTaskDto first = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Implement", "worker", TaskId: "implement"));
        MissionTaskDto second = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Test", "tester", DependsOn: [first.Id], TaskId: "test"));
        await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, first.Id, "release", UseWorktree: false));
        await runtime.PauseMissionAsync(new MissionControlRequest(mission.Id));
        provider.Release();

        for (int i = 0; i < 100 && (await runtime.GetMissionAsync(mission.Id))!.Tasks.First(task => task.Id == first.Id).Status != "Completed"; i++)
            await Task.Delay(20);
        MissionDto paused = (await runtime.GetMissionAsync(mission.Id))!;
        Assert.Equal("Paused", paused.Status);
        Assert.Equal("Pending", paused.Tasks.First(task => task.Id == second.Id).Status);

        await runtime.ResumeMissionAsync(new MissionControlRequest(mission.Id));
        for (int i = 0; i < 100 && (await runtime.GetMissionAsync(mission.Id))!.Status != "Completed"; i++)
            await Task.Delay(20);
        Assert.Equal("Completed", (await runtime.GetMissionAsync(mission.Id))!.Status);
    }

    [Fact]
    public async Task CancelMissionTask_StopsTurnAndPersistsCancelledStatus()
    {
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = _directory };
        using SqliteSessionStore store = new(_directory);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        ReleasingProvider provider = new();
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [provider]);
        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(_workspace, "Build the feature"));
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Implement", "worker"));
        await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, task.Id, "release", UseWorktree: false));

        Assert.True(await runtime.CancelMissionTaskAsync(new CancelMissionTaskRequest(mission.Id, task.Id)));

        MissionDto cancelled = (await runtime.GetMissionAsync(mission.Id))!;
        Assert.Equal("Cancelled", cancelled.Status);
        Assert.Equal("Cancelled", Assert.Single(cancelled.Tasks).Status);
        Assert.Equal("Cancelled", Assert.Single(Assert.Single(cancelled.Tasks).Attempts).Status);
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch { }
    }
}
