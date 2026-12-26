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

    [Fact]
    public void FindWriteScopeOverlaps_NormalizesSlashesAndDetectsNestedPaths()
    {
        MissionTaskDto first = MakeTaskWithScope("write-parent", ["./src\\feature//"]);
        MissionTaskDto second = MakeTaskWithScope("write-child", ["src/feature/main.cs"]);

        MissionTaskScopeConflict conflict = Assert.Single(MissionTaskGraph.FindWriteScopeOverlaps([second, first]));

        Assert.Equal("write-child", conflict.FirstTaskId);
        Assert.Equal("write-parent", conflict.SecondTaskId);
        Assert.Equal(["src/feature/main.cs"], conflict.OverlappingPaths);
    }

    [Fact]
    public void FindWriteScopeOverlaps_ReportsIndependentExactPathConflictDeterministically()
    {
        MissionTaskDto first = MakeTaskWithScope("b-task", ["src/shared.cs"]);
        MissionTaskDto second = MakeTaskWithScope("a-task", ["src\\shared.cs"]);

        MissionTaskScopeConflict conflict = Assert.Single(MissionTaskGraph.FindWriteScopeOverlaps([first, second]));

        Assert.Equal("a-task", conflict.FirstTaskId);
        Assert.Equal("b-task", conflict.SecondTaskId);
        Assert.Equal(["src/shared.cs"], conflict.OverlappingPaths);
    }

    [Fact]
    public void FindWriteScopeOverlaps_ExemptsTasksConnectedByTransitiveDependency()
    {
        MissionTaskDto first = MakeTaskWithScope("first", ["src/shared"], dependencies: []);
        MissionTaskDto second = MakeTask("middle", dependencies: ["first"]);
        MissionTaskDto third = MakeTaskWithScope("last", ["src/shared/file.cs"], dependencies: ["middle"]);

        Assert.Empty(MissionTaskGraph.FindWriteScopeOverlaps([first, second, third]));
    }

    [Fact]
    public void FindWriteScopeOverlaps_IgnoresEmptyScopes()
    {
        MissionTaskDto first = MakeTaskWithScope("a", ["", "   "]);
        MissionTaskDto second = MakeTaskWithScope("b", []);

        Assert.Empty(MissionTaskGraph.FindWriteScopeOverlaps([first, second]));
    }

    [Fact]
    public void FindWriteScopeOverlaps_RejectsWorkspaceEscapingScopes()
    {
        Assert.Throws<InvalidOperationException>(() => MissionTaskGraph.FindWriteScopeOverlaps(
            [MakeTaskWithScope("a", ["../../outside"])]));
    }

    private static MissionTaskDto MakeTask(string id, string status = "Pending", params string[] dependencies)
        => new(id, "mission", id, "worker", status, dependencies, [], [], []);

    private static MissionTaskDto MakeTaskWithScope(string id, IReadOnlyList<string> scope, params string[] dependencies)
        => new(id, "mission", id, "worker", "Pending", dependencies, scope, [], []);
}
