using PocketPilot.Contracts;
using PocketPilot.Runtime.Orchestration;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionTaskGraphTests
{
    [Fact]
    public void ReadyTasks_OnlyIncludesPendingTasksWithCompletedDependencies()
    {
        MissionTaskDto first = MakeTask("a");
        MissionTaskDto second = MakeTask("b", dependencies: ["a"]);
        MissionTaskDto third = MakeTask("c", "Completed");
        Assert.Equal([first], MissionTaskGraph.GetReadyTasks([first, second, third]));
    }

    [Fact]
    public void Validate_RejectsMissingDependencyAndCycle()
    {
        Assert.Throws<InvalidOperationException>(() => MissionTaskGraph.Validate([MakeTask("a", dependencies: ["missing"])]));
        Assert.Throws<InvalidOperationException>(() => MissionTaskGraph.Validate([MakeTask("a", dependencies: ["b"]), MakeTask("b", dependencies: ["a"])]));
    }

    private static MissionTaskDto MakeTask(string id, string status = "Pending", params string[] dependencies)
        => new(id, "mission", id, "worker", status, dependencies, [], [], []);
}
