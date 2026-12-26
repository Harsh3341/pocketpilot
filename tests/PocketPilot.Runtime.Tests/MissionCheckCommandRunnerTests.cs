using PocketPilot.Runtime.Orchestration;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionCheckCommandRunnerTests
{
    [Fact]
    public async Task RunAsync_TimeoutReturnsWithinBoundAndKeepsOutputWithinLimit()
    {
        string executable = OperatingSystem.IsWindows() ? "ping.exe" : "sleep";
        string arguments = OperatingSystem.IsWindows() ? "-n 10 127.0.0.1" : "10";
        DateTimeOffset started = DateTimeOffset.UtcNow;

        MissionCheckCommandRunner.Result result = await MissionCheckCommandRunner.RunAsync(
            Environment.CurrentDirectory, $"{executable} {arguments}", TimeSpan.FromSeconds(1));

        Assert.True(result.TimedOut);
        Assert.Null(result.ExitCode);
        Assert.Contains("[check timed out after 1 seconds]", result.Output, StringComparison.Ordinal);
        Assert.True(result.Output.Length <= MissionCheckCommandRunner.MaximumOutputCharacters);
        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task RunAsync_CancellationStopsTheCheckAndPropagatesCancellation()
    {
        string executable = OperatingSystem.IsWindows() ? "ping.exe" : "sleep";
        string arguments = OperatingSystem.IsWindows() ? "-n 10 127.0.0.1" : "10";
        using CancellationTokenSource cancellation = new(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MissionCheckCommandRunner.RunAsync(
            Environment.CurrentDirectory, $"{executable} {arguments}", TimeSpan.FromSeconds(10), cancellation.Token));
    }
}
