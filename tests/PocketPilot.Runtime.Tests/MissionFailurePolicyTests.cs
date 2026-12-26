using PocketPilot.Contracts;
using PocketPilot.Runtime.Orchestration;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionFailurePolicyTests
{
    [Fact]
    public void RepairStopsAtLimitOrRepeatedFailure()
    {
        MissionAttemptDto first = new("1", "task", 1, "mock", "Failed", DateTimeOffset.UtcNow, Failure: "build failed");
        MissionAttemptDto second = first with { Id = "2", Number = 2, Failure = "BUILD  failed" };
        Assert.True(MissionFailurePolicy.EvaluateRepair([first]).Allowed);
        Assert.False(MissionFailurePolicy.EvaluateRepair([first, second]).Allowed);
        Assert.False(MissionFailurePolicy.EvaluateRepair([first, second with { Failure = "other" }, first with { Id = "3", Number = 3 }]).Allowed);
    }

    [Fact]
    public void UnknownOrUncertainActionsAreNeverAutomaticallyReplayed()
    {
        Assert.Equal(MissionFailureKind.Interrupted, MissionFailurePolicy.ClassifyTurn(TurnStatus.Interrupted));
        Assert.Equal(MissionFailureKind.Unknown, MissionFailurePolicy.ClassifyTurn(TurnStatus.Failed));
        Assert.False(MissionFailurePolicy.CanAutomaticallyRetry(MissionFailureKind.Transient, false));
        Assert.False(MissionFailurePolicy.CanAutomaticallyRetry(MissionFailureKind.Unknown, true));
        Assert.True(MissionFailurePolicy.CanAutomaticallyRetry(MissionFailureKind.Transient, true));
    }

    [Fact]
    public void CheckOwnershipMustBeUnambiguous()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        MissionTaskDto task = new("t", "m", "Task", "worker", "Completed", [], [], ["dotnet test"], []);
        MissionDto mission = new("m", ".", "Goal", "Running", "Auto", now, now, [task]);
        Assert.Equal(task, MissionFailurePolicy.FindCheckOwner(mission, "dotnet test"));
        Assert.Null(MissionFailurePolicy.FindCheckOwner(mission with { Tasks = [task, task with { Id = "other" }] }, "dotnet test"));
        MissionVerificationCheckDto check = new("c", "m", "candidate", "dotnet test", ".", "Failed", 1, now, now, now, "failed");
        Assert.Equal(MissionFailureKind.Verification, MissionFailurePolicy.ClassifyCheck(check));
        Assert.Equal(MissionFailureKind.Unknown, MissionFailurePolicy.ClassifyCheck(check with { ExitCode = null }));
    }
}
