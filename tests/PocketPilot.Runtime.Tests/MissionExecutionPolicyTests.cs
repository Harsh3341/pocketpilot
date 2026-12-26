using PocketPilot.Contracts;
using PocketPilot.Runtime.Orchestration;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionExecutionPolicyTests
{
    private static MissionDto Mission(string mode = "Auto")
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        MissionTaskDto first = new("a", "m", "Backend", "Implementer", "Pending", [], ["src/api"], ["dotnet test"], []);
        MissionTaskDto second = new("b", "m", "UI", "Implementer", "Pending", [], ["src/ui"], [], []);
        return new MissionDto("m", ".", "Goal", "Draft", mode, now, now, [first, second]) { MaxConcurrency = 2 };
    }

    [Fact]
    public void AutoChoosesParallelOnlyForIndependentDisjointTasks()
    {
        MissionDto mission = Mission();
        Assert.Equal("Team", MissionExecutionPolicy.Decide(mission).Strategy);
        Assert.Equal("Solo", MissionExecutionPolicy.Decide(mission with
        {
            Tasks = [mission.Tasks[0], mission.Tasks[1] with { DependsOn = ["a"] }]
        }).Strategy);
    }

    [Fact]
    public void ApprovalIsBoundToPlanAndDebateRequiresDistinctReadOnlyProviders()
    {
        MissionDto mission = Mission("Autopilot");
        Assert.Equal("AwaitingApproval", MissionExecutionPolicy.Decide(mission).Strategy);
        mission = mission with { Events = [new MissionEventDto(1, "PlanApproved", "Approved", MissionExecutionPolicy.Fingerprint(mission), DateTimeOffset.UtcNow)] };
        Assert.True(MissionExecutionPolicy.IsApproved(mission));
        Assert.False(MissionExecutionPolicy.IsApproved(mission with { Goal = "Changed" }));
        MissionDto debate = Mission("Debate");
        Assert.Throws<InvalidOperationException>(() => MissionExecutionPolicy.EnsureDebateDispatch(debate, "other"));
        MissionExecutionPolicy.EnsureDebateDispatch(debate, "claude");
        MissionAttemptDto attempt = new("x", "a", 1, "claude", "Completed", DateTimeOffset.UtcNow);
        debate = debate with { Tasks = [debate.Tasks[0] with { Attempts = [attempt] }, debate.Tasks[1]] };
        Assert.Throws<InvalidOperationException>(() => MissionExecutionPolicy.EnsureDebateDispatch(debate, "claude"));
        MissionExecutionPolicy.EnsureDebateDispatch(debate, "codex");
    }
}
