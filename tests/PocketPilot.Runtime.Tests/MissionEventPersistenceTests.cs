using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionEventPersistenceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pp-mission-events-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void AppendedEvents_HaveUniqueOrderedSequencesAndSurviveReopen()
    {
        Directory.CreateDirectory(_directory);
        string missionId;
        using (SqliteSessionStore store = new(_directory))
        {
            var mission = store.CreateMission("C:/work", "Build feature");
            missionId = mission.Id;
            var task = store.AddMissionTask(new(mission.Id, "Implement", "worker"));
            DateTimeOffset createdAt = DateTimeOffset.Parse("2026-01-02T03:04:05+00:00");

            var first = store.AppendMissionEvent(mission.Id, "MissionStarted", "Running", "Mission started.", createdAt: createdAt);
            var second = store.AppendMissionEvent(mission.Id, "TaskStarted", "Running", "Implement started.", task.Id, createdAt.AddSeconds(1));

            Assert.Equal(1, first.Sequence);
            Assert.Equal(2, second.Sequence);
            Assert.Equal(task.Id, second.TaskId);
            Assert.Equal(new[] { first, second }, store.ListMissionEvents(mission.Id));
            Assert.Equal(new[] { first, second }, store.GetMission(mission.Id)!.Events);
        }

        using SqliteSessionStore reopened = new(_directory);
        var persisted = reopened.GetMission(missionId)!.Events;
        Assert.Equal(new long[] { 1, 2 }, persisted.Select(item => item.Sequence));
        Assert.Equal("MissionStarted", persisted[0].Kind);
        Assert.Equal("TaskStarted", persisted[1].Kind);
    }

    public void Dispose() { try { Directory.Delete(_directory, recursive: true); } catch { } }
}
