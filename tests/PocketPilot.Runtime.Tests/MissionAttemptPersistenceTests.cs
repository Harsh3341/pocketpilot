using PocketPilot.Runtime.Persistence;
using PocketPilot.Contracts;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionAttemptPersistenceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pp-attempt-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void AttemptLifecycle_PersistsAndHydratesReferencesAndStatuses()
    {
        Directory.CreateDirectory(_directory);
        using SqliteSessionStore store = new(_directory);
        string workspace = Path.Combine(_directory, "workspace");
        Directory.CreateDirectory(workspace);
        var mission = store.CreateMission(workspace, "Implement login");
        var task = store.AddMissionTask(new(mission.Id, "Implement auth", "implementer"));
        var attempt = store.StartMissionAttempt(mission.Id, task.Id, "codex", null, null, null);
        Assert.Equal("Running", attempt.Status);
        Assert.Equal("Running", store.GetMission(mission.Id)!.Status);
        store.AttachMissionAttempt(attempt.Id, "session-1", "turn-1");
        store.CompleteMissionAttempt(attempt.Id, "Completed");
        var persisted = Assert.Single(Assert.Single(store.GetMission(mission.Id)!.Tasks).Attempts);
        Assert.Equal("Completed", persisted.Status);
        Assert.Equal("session-1", persisted.SessionId);
        Assert.Equal("turn-1", persisted.TurnId);
        Assert.Equal("Completed", store.GetMission(mission.Id)!.Status);
    }

    [Fact]
    public void Recovery_FailsAttemptPersistedBeforeTurnReferenceAndUpdatesMission()
    {
        Directory.CreateDirectory(_directory);
        using SqliteSessionStore store = new(_directory);
        string workspace = Path.Combine(_directory, "workspace");
        Directory.CreateDirectory(workspace);
        var mission = store.CreateMission(workspace, "Implement login");
        var task = store.AddMissionTask(new(mission.Id, "Implement auth", "implementer"));
        var attempt = store.StartMissionAttempt(mission.Id, task.Id, "codex", null, null, null);

        store.RecoverInterruptedState();

        var recovered = Assert.Single(Assert.Single(store.GetMission(mission.Id)!.Tasks).Attempts);
        Assert.Equal(attempt.Id, recovered.Id);
        Assert.Equal("Failed", recovered.Status);
        Assert.Equal("Failed", store.GetMission(mission.Id)!.Status);
        Assert.Contains(store.GetMission(mission.Id)!.Events, item => item.Kind == "TaskFailed" && item.TaskId == task.Id);
    }

    [Fact]
    public void Recovery_ReconcilesCompletedTurnBeforeAttemptTrackerRan()
    {
        Directory.CreateDirectory(_directory);
        using SqliteSessionStore store = new(_directory);
        string workspace = Path.Combine(_directory, "workspace");
        Directory.CreateDirectory(workspace);
        var mission = store.CreateMission(workspace, "Implement login");
        var task = store.AddMissionTask(new(mission.Id, "Implement auth", "implementer"));
        WorkspaceDto registered = store.EnsureWorkspace(workspace);
        SessionDto session = store.CreateSession(registered.Id, "codex", workspace, title: "Mission test");
        TurnDto turn = store.CreateTurn(session.Id, "Task prompt");
        var attempt = store.StartMissionAttempt(mission.Id, task.Id, "codex", session.Id, turn.Id, null);
        store.CompleteTurn(turn.Id, TurnStatus.Completed, "done", null, new TurnUsageDto(12, 3, 1, 0, null, null, null, null));

        store.RecoverInterruptedState();

        MissionDto recovered = store.GetMission(mission.Id)!;
        Assert.Equal("Completed", recovered.Status);
        Assert.Equal(12L, recovered.Tasks.Single().Attempts.Single().Usage?.InputTokens);
        Assert.Equal("Completed", Assert.Single(Assert.Single(recovered.Tasks).Attempts).Status);
        Assert.Equal(attempt.Id, Assert.Single(Assert.Single(recovered.Tasks).Attempts).Id);
        Assert.Contains(recovered.Events, item => item.Kind == "TaskCompleted" && item.TaskId == task.Id);
    }

    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
}
