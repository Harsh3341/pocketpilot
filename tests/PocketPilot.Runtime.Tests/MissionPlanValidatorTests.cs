using PocketPilot.Contracts;
using PocketPilot.Runtime.Orchestration;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionPlanValidatorTests
{
    private static ProposedMissionTask Task(string id, string[]? dependencies = null, string[]? scope = null)
        => new(id, id, "implementer", dependencies ?? [], scope ?? ["src"], ["dotnet test"], 15, []);

    private static MissionDto Existing(params MissionTaskDto[] tasks)
        => new("mission", ".", "goal", "Paused", "Manual", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, tasks);

    [Fact]
    public void Validate_OrdersDependenciesDeterministically()
    {
        MissionPlanValidation result = MissionPlanValidator.Validate(new([Task("b", ["a"]), Task("a")]));
        Assert.True(result.IsValid);
        Assert.Equal(["a", "b"], result.DependencyOrder);
    }

    [Fact]
    public void Validate_RejectsCyclesMissingDependenciesAndUnsafePaths()
    {
        MissionPlanValidation result = MissionPlanValidator.Validate(new([
            Task("a", ["b", "missing"], ["../outside", "C:/outside"]),
            Task("b", ["a"])
        ]));
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("cycle", StringComparison.Ordinal));
        Assert.Contains(result.Errors, error => error.Contains("missing task", StringComparison.Ordinal));
        Assert.Equal(2, result.Errors.Count(error => error.Contains("invalid workspace-relative", StringComparison.Ordinal)));
    }

    [Fact]
    public void Validate_PreservesCompletedTasksAndRequiresApprovalForExpansion()
    {
        MissionTaskDto completed = new("a", "mission", "a", "implementer", "Completed", [], ["src"], ["dotnet test"], []);
        MissionPlanValidation result = MissionPlanValidator.Validate(new([
            Task("a") with { Name = "changed" },
            Task("b", ["a"], ["secrets"]) with { Permissions = ["network"] }
        ]), Existing(completed));
        Assert.False(result.IsValid);
        Assert.True(result.RequiresExpansionApproval);
        Assert.Contains(result.Errors, error => error.Contains("must be preserved", StringComparison.Ordinal));
        Assert.Contains(result.ApprovalReasons, reason => reason.Contains("secrets", StringComparison.Ordinal));
        Assert.Contains(result.ApprovalReasons, reason => reason.Contains("network", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_AllowsNarrowedScopeAndApprovedPermissions()
    {
        MissionTaskDto previous = new("a", "mission", "a", "implementer", "Pending", [], ["src"], ["dotnet test"], []);
        MissionPlanValidation result = MissionPlanValidator.Validate(new([
            Task("a", scope: ["./src\\feature"]) with { Permissions = ["network"] }
        ]), Existing(previous), ["network"]);
        Assert.True(result.IsValid);
        Assert.False(result.RequiresExpansionApproval);
    }
}
