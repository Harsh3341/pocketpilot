using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Providers.Antigravity;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Represents the AntigravityProviderTests type in PocketPilot.
/// It groups related behavior and data used by the application.
/// </summary>
public sealed class AntigravityProviderTests : IDisposable
{
    private readonly string _tempDir;
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
    /// </summary>
    public AntigravityProviderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pp-agy-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }
    /// <summary>
    /// Performs the Dispose operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
    /// <summary>
    /// Performs the ResolveCliPath_RespectsExplicitAbsolutePath operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void ResolveCliPath_RespectsExplicitAbsolutePath()
    {
        string fakeBin = Path.Combine(_tempDir, "custom-agy.exe");
        string resolved = AntigravityProvider.ResolveCliPath(fakeBin);
        Assert.Equal(Path.GetFullPath(fakeBin), resolved);
    }
    /// <summary>
    /// Performs the ResolveCliPath_RespectsCustomCommandName operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void ResolveCliPath_RespectsCustomCommandName()
    {
        string resolved = AntigravityProvider.ResolveCliPath("my-agy-wrapper");
        Assert.Equal("my-agy-wrapper", resolved);
    }
    /// <summary>
    /// Performs the Runtime_RegistersAntigravityProvider_AndCreatesSession operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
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
