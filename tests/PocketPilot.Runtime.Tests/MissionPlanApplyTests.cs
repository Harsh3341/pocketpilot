using PocketPilot.Contracts;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionPlanApplyTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pp-plan-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Apply_RequiresCurrentSequenceAndExplicitScopeApproval()
    {
        using SqliteSessionStore store = new(_directory);
        MissionDto mission = store.CreateMission(_directory, "Goal");
        MissionTaskDto task = store.AddMissionTask(new(mission.Id, "Implement", "implementer", WriteScope: ["src"]));
        mission = store.GetMission(mission.Id)!;
        MissionPlanProposal proposal = new([new(task.Id, task.Name, task.Role, [], ["src", "docs"], [], 20, [])]);
        Assert.Throws<InvalidOperationException>(() => store.ApplyMissionPlan(new(mission.Id, proposal, mission.Sequence - 1, true)));
        Assert.Throws<InvalidOperationException>(() => store.ApplyMissionPlan(new(mission.Id, proposal, mission.Sequence, false)));
        Assert.Equal(["src"], Assert.Single(store.GetMission(mission.Id)!.Tasks).WriteScope);
        store.ApplyMissionPlan(new(mission.Id, proposal, mission.Sequence, true));
        MissionTaskDto saved = Assert.Single(store.GetMission(mission.Id)!.Tasks);
        Assert.Equal(["src", "docs"], saved.WriteScope);
        Assert.Equal(20, saved.EstimatedMinutes);
        Assert.Empty(saved.Attempts);
    }

    [Fact]
    public void Apply_PreservesHistoryAndRemapsNewDependencies()
    {
        using SqliteSessionStore store = new(_directory);
        MissionDto mission = store.CreateMission(_directory, "Goal");
        MissionTaskDto task = store.AddMissionTask(new(mission.Id, "Inspect", "explorer"));
        MissionAttemptDto attempt = store.StartMissionAttempt(mission.Id, task.Id, "test", null, null, null);
        store.CompleteMissionAttempt(attempt.Id, "Completed");
        mission = store.GetMission(mission.Id)!;
        ProposedMissionTask preserved = new(task.Id, task.Name, task.Role, [], [], [], 15, []);
        ProposedMissionTask next = new("draft", "Implement", "implementer", [task.Id], [], [], 30, []);
        Assert.Throws<InvalidOperationException>(() => store.ApplyMissionPlan(new(mission.Id, new([next with { DependsOn = [] }]), mission.Sequence, true)));
        store.ApplyMissionPlan(new(mission.Id, new([preserved, next]), mission.Sequence, true));
        MissionDto saved = store.GetMission(mission.Id)!;
        Assert.Equal(2, saved.Tasks.Count);
        Assert.Equal(attempt.Id, Assert.Single(saved.Tasks.Single(t => t.Id == task.Id).Attempts).Id);
        MissionTaskDto added = saved.Tasks.Single(t => t.Id != task.Id);
        Assert.Equal([task.Id], added.DependsOn);
        Assert.NotEqual("draft", added.Id);
    }

    [Fact]
    public void Apply_RejectsUnenforceablePermissionsEvenWithApproval()
    {
        using SqliteSessionStore store = new(_directory);
        MissionDto mission = store.CreateMission(_directory, "Goal");
        MissionPlanProposal proposal = new([new("a", "A", "worker", [], [], [], 10, ["network"])]);
        Assert.Throws<InvalidOperationException>(() => store.ApplyMissionPlan(new(mission.Id, proposal, mission.Sequence, true)));
        Assert.Empty(store.GetMission(mission.Id)!.Tasks);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
