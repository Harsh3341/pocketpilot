using PocketPilot.Contracts;
using PocketPilot.Runtime.Orchestration;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionDispatchBudgetTests
{
    [Fact]
    public void LimitsCountAttemptsAndWallTimeFromFirstAttempt()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        MissionAttemptDto attempt = new("a", "t", 1, "mock", "Failed", now.AddSeconds(-10));
        MissionTaskDto task = new("t", "m", "Task", "worker", "Failed", [], [], [], [attempt]);
        MissionDto mission = new("m", ".", "Goal", "Failed", "Auto", now, now, [task]);
        Assert.Null(MissionDispatchBudget.GetExhaustion(mission, now));
        Assert.Null(MissionDispatchBudget.GetExhaustion(mission with { MaxElapsedSeconds = 11 }, now));
        Assert.Contains("elapsed", MissionDispatchBudget.GetExhaustion(mission with { MaxElapsedSeconds = 10 }, now));
        Assert.Contains("turns", MissionDispatchBudget.GetExhaustion(mission with { MaxDispatchTurns = 1 }, now));
    }

    [Fact]
    public void StorePersistsLimitsAndRejectsFurtherAttemptsIncludingRetries()
    {
        string directory = Path.Combine(Path.GetTempPath(), "pp-budget-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using SqliteSessionStore store = new(directory);
            MissionDto mission = store.CreateMission(directory, "Goal", "Manual", maxDispatchTurns: 1, maxElapsedSeconds: 60);
            MissionTaskDto task = store.AddMissionTask(new AddMissionTaskRequest(mission.Id, "Task", "worker"));
            MissionAttemptDto attempt = store.StartMissionAttempt(mission.Id, task.Id, "mock", null, null, null);
            store.CompleteMissionAttempt(attempt.Id, "Failed", "failure");
            MissionDto reloaded = store.GetMission(mission.Id)!;
            Assert.Equal(1, reloaded.MaxDispatchTurns);
            Assert.Equal(60, reloaded.MaxElapsedSeconds);
            Assert.Throws<InvalidOperationException>(() => store.StartMissionAttempt(mission.Id, task.Id, "mock", null, null, null));
            Assert.Throws<ArgumentOutOfRangeException>(() => store.CreateMission(directory, "Goal", maxDispatchTurns: 0));
        }
        finally { Directory.Delete(directory, true); }
    }
}
