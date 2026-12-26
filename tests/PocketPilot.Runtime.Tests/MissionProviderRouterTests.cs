using PocketPilot.Runtime.Orchestration;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionProviderRouterTests
{
    [Theory]
    [InlineData("architect", "claude")]
    [InlineData("Security Reviewer", "claude")]
    [InlineData("implementer", "codex")]
    [InlineData("tester", "codex")]
    public void ChooseProvider_UsesRolePreferenceWhenRegistered(string role, string expected)
    {
        MissionProviderRouter router = new(["codex", "claude", "acp-z"]);

        Assert.Equal(expected, router.ChooseProvider(role));
    }

    [Fact]
    public void ChooseProvider_UsesExplicitRegisteredProvider()
    {
        MissionProviderRouter router = new(["codex", "claude"]);

        Assert.Equal("codex", router.ChooseProvider("architect", " CODEX "));
    }

    [Fact]
    public void ChooseProvider_RequiresAnExplicitChoiceWhenAutomaticAssignmentIsUnavailable()
    {
        MissionProviderRouter router = new(["zeta", "Beta", "alpha"]);

        InvalidOperationException unknownRole = Assert.Throws<InvalidOperationException>(() => router.ChooseProvider("unknown role"));
        Assert.Contains("has no automatic provider assignment", unknownRole.Message);
        Assert.Contains("alpha, Beta, zeta", unknownRole.Message);

        InvalidOperationException unavailableRole = Assert.Throws<InvalidOperationException>(
            () => new MissionProviderRouter(["codex", "acp"]).ChooseProvider("reviewer"));
        Assert.Contains("prefers 'claude', which is not registered", unavailableRole.Message);
    }

    [Fact]
    public void ChooseProvider_UsesOnlyRegisteredProviderWhenItIsTheOnlyChoice()
    {
        Assert.Equal("acp-z", new MissionProviderRouter(["acp-z"]).ChooseProvider("unknown role"));
        Assert.Equal("acp-z", new MissionProviderRouter(["acp-z"]).ChooseProvider("tester"));
    }

    [Fact]
    public void ChooseProvider_ReportsMissingProviderAndUnknownExplicitProvider()
    {
        InvalidOperationException emptyError = Assert.Throws<InvalidOperationException>(
            () => new MissionProviderRouter([]).ChooseProvider("tester"));
        Assert.Contains("No mission providers are registered", emptyError.Message);

        InvalidOperationException requestedError = Assert.Throws<InvalidOperationException>(
            () => new MissionProviderRouter(["claude"]).ChooseProvider("architect", "codex"));
        Assert.Contains("Requested mission provider 'codex' is not registered", requestedError.Message);
        Assert.Contains("claude", requestedError.Message);
    }
}
