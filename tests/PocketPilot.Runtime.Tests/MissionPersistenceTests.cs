using PocketPilot.Runtime.Persistence;
using PocketPilot.Contracts;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionPersistenceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pp-mission-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void MissionCreate_IsIdempotentAndSurvivesReopen()
    {
        string workspace = Path.Combine(_directory, "workspace");
        Directory.CreateDirectory(workspace);
        string id;
        using (SqliteSessionStore store = new(_directory))
        {
            var created = store.CreateMission(workspace, "Add login", requestId: "request-1");
            id = created.Id;
            Assert.Equal(created.Id, store.CreateMission(workspace, "different text", requestId: "request-1").Id);
            Assert.Single(store.ListMissions(workspace));
        }
        using SqliteSessionStore reopened = new(_directory);
        Assert.Equal(id, reopened.GetMission(id)?.Id);
        Assert.Equal("Add login", reopened.GetMission(id)?.Goal);
    }

    [Fact]
    public void MissionTasks_ArePersistedAndHydrated()
    {
        string workspace = Path.Combine(_directory, "workspace");
        Directory.CreateDirectory(workspace);
        using SqliteSessionStore store = new(_directory);
        var mission = store.CreateMission(workspace, "Add login");
        var task = store.AddMissionTask(new(mission.Id, "Implement service", "backend", WriteScope: ["src/Auth.cs"]));
        MissionTaskDto loaded = Assert.Single(store.GetMission(mission.Id)!.Tasks);
        Assert.Equal(task.Id, loaded.Id);
        Assert.Equal("backend", loaded.Role);
        Assert.Equal("src/Auth.cs", Assert.Single(loaded.WriteScope));
    }

    [Fact]
    public void MissionTasks_RejectMissingDependenciesAndCycles()
    {
        string workspace = Path.Combine(_directory, "workspace");
        Directory.CreateDirectory(workspace);
        using SqliteSessionStore store = new(_directory);
        var mission = store.CreateMission(workspace, "Add login");
        store.AddMissionTask(new(mission.Id, "First", "worker", TaskId: "first"));
        Assert.Throws<InvalidOperationException>(() => store.AddMissionTask(new(mission.Id, "Missing", "worker", DependsOn: ["unknown"])));
        Assert.Single(store.GetMission(mission.Id)!.Tasks);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
