using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Providers.Antigravity;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class AntigravityProviderTests : IDisposable
{
    private readonly string _tempDir;

    public AntigravityProviderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pp-agy-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void ResolveCliPath_RespectsExplicitAbsolutePath()
    {
        string fakeBin = Path.Combine(_tempDir, "custom-agy.exe");
        string resolved = AntigravityProvider.ResolveCliPath(fakeBin);
        Assert.Equal(Path.GetFullPath(fakeBin), resolved);
    }

    [Fact]
    public void ResolveCliPath_RespectsCustomCommandName()
    {
        string resolved = AntigravityProvider.ResolveCliPath("my-agy-wrapper");
        Assert.Equal("my-agy-wrapper", resolved);
    }

    [Fact]
    public async Task Runtime_RegistersAntigravityProvider_AndCreatesSession()
    {
        AppConfig config = new()
        {
            AllowedRoots = [_tempDir],
            DataDir = Path.Combine(_tempDir, ".data"),
            AntigravityBin = Path.Combine(_tempDir, "agy"),
        };

        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 60);
        AntigravityProvider antigravity = new(config, approvals);

        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [antigravity]);
        RuntimeStatusDto status = await runtime.GetStatusAsync();

        Assert.Contains("antigravity", status.Providers);

        SessionDto session = await runtime.CreateSessionAsync(new CreateSessionRequest("antigravity", _tempDir, Title: "Agy Task"));
        Assert.Equal("antigravity", session.Provider);
        Assert.Equal("Agy Task", session.Title);
    }
}
