using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Ipc;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionWrapSessionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pp-wrap-session-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task WrapSession_CreatesLinkedPendingMissionWithoutChangingSessionHistory()
    {
        string workspace = Path.Combine(_directory, "workspace");
        Directory.CreateDirectory(workspace);
        string endpoint = OperatingSystem.IsWindows()
            ? "pocketpilot-wrap-test-" + Guid.NewGuid().ToString("N")
            : Path.Combine(_directory, "runtime.sock");
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = _directory, IpcEndpoint = endpoint };
        using SqliteSessionStore store = new(_directory);
        WorkspaceDto ws = store.EnsureWorkspace(workspace);
        SessionDto session = store.CreateSession(ws.Id, "codex", workspace, title: "Existing work");
        TurnDto existingTurn = store.CreateTurn(session.Id, "Keep this history");
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, []);
        await using RuntimeIpcServer server = new(runtime, endpoint);
        await server.StartAsync();
        await using RuntimeIpcClient client = new(endpoint);

        MissionDto mission = await client.WrapSessionAsync(new(session.Id, workspace, "Continue the existing work"));

        Assert.Equal(session.Id, mission.SourceSessionId);
        Assert.Equal(Path.GetFullPath(workspace), mission.WorkspacePath);
        MissionTaskDto task = Assert.Single(mission.Tasks);
        Assert.Equal("Pending", task.Status);
        Assert.Empty(task.Attempts);
        Assert.Equal(existingTurn.Id, Assert.Single(store.ListTurns(session.Id)).Id);
        Assert.Throws<InvalidOperationException>(() => runtime.WrapSessionAsync(new(session.Id, _directory, "Wrong workspace")).GetAwaiter().GetResult());
        Assert.Throws<InvalidOperationException>(() => runtime.WrapSessionAsync(new("missing-session", workspace, "Missing session")).GetAwaiter().GetResult());
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
