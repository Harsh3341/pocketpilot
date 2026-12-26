using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionProviderRoutingRuntimeTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pp-mission-routing-" + Guid.NewGuid().ToString("N"));
    private readonly string _workspace;

    public MissionProviderRoutingRuntimeTests()
    {
        _workspace = Path.Combine(_directory, "workspace");
        Directory.CreateDirectory(_workspace);
    }

    private sealed class RoutingProvider(string name) : IAgentProvider
    {
        public string Name => name;

        public Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "Done.", DateTimeOffset.UtcNow));
            return Task.CompletedTask;
        }

        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);
        public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default)
            => Task.FromResult<SavedSessionInfoDto?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task StartMissionTask_UsesRolePreferredRegisteredProvider()
    {
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = _directory };
        using SqliteSessionStore store = new(_directory);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals,
            [new RoutingProvider("claude"), new RoutingProvider("codex")]);

        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(_workspace, "Verify the change"));
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Run checks", "tester"));

        MissionAttemptDto attempt = await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, task.Id, UseWorktree: false));

        Assert.Equal("codex", attempt.Provider);
    }

    [Fact]
    public async Task StartMissionTask_UsesExplicitRegisteredProviderForAnyRole()
    {
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = _directory };
        using SqliteSessionStore store = new(_directory);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals,
            [new RoutingProvider("claude"), new RoutingProvider("codex")]);

        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(_workspace, "Review the change"));
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Review", "architect"));

        MissionAttemptDto attempt = await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, task.Id, "codex", UseWorktree: false));

        Assert.Equal("codex", attempt.Provider);
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch { }
    }
}
