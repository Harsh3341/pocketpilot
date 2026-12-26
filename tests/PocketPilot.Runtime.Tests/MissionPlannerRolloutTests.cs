using PocketPilot.Runtime.Orchestration;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionPlannerRolloutTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("true", false)]
    [InlineData("0", false)]
    [InlineData("1", true)]
    public void Rollout_RequiresExplicitOptIn(string? value, bool expected)
    {
        Assert.Equal(expected, MissionPlannerRollout.IsEnabled(value));
    }

    [Fact]
    public void DisabledPlanner_RejectsUse()
    {
        Assert.Throws<InvalidOperationException>(() => MissionPlannerRollout.RequireEnabled(false));
        MissionPlannerRollout.RequireEnabled(true);
    }
}
