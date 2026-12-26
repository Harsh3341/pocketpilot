using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Ipc;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

/// <summary>
/// Verifies mission operations through the local runtime IPC boundary.
/// </summary>
public sealed class MissionIpcTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "pp-mission-ipc-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _workspacePath;

    public MissionIpcTests()
    {
        Directory.CreateDirectory(_tempDir);
        _workspacePath = Path.Combine(_tempDir, "workspace");
        Directory.CreateDirectory(_workspacePath);
    }

    [Fact]
    public async Task IpcClient_RoundTripsMissionCreationListingRetrievalAndTaskAddition()
    {
        string endpoint = OperatingSystem.IsWindows()
            ? "pocketpilot-mission-test-" + Guid.NewGuid().ToString("N")
            : Path.Combine(_tempDir, "mission.sock");
        AppConfig config = new() { AllowedRoots = [_tempDir], DataDir = _tempDir, IpcEndpoint = endpoint };
        using SqliteSessionStore store = new(_tempDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, []);
        await using RuntimeIpcServer server = new(runtime, endpoint);
        await server.StartAsync();
        await using RuntimeIpcClient client = new(endpoint);

        MissionDto created = await client.CreateMissionAsync(new CreateMissionRequest(_workspacePath, "Add mission IPC coverage"));
        Assert.Equal(_workspacePath, created.WorkspacePath);
        Assert.Equal("Add mission IPC coverage", created.Goal);
        Assert.Empty(created.Tasks);

        MissionDto listed = Assert.Single(await client.ListMissionsAsync(_workspacePath));
        Assert.Equal(created.Id, listed.Id);

        MissionDto? fetched = await client.GetMissionAsync(created.Id);
        Assert.NotNull(fetched);
        Assert.Equal(created.Id, fetched.Id);

        MissionTaskDto task = await client.AddMissionTaskAsync(new AddMissionTaskRequest(
            created.Id,
            "Implement IPC test",
            "tester",
            WriteScope: ["tests/PocketPilot.Runtime.Tests/MissionIpcTests.cs"],
            RequiredChecks: ["dotnet test"]));
        Assert.Equal(created.Id, task.MissionId);
        Assert.Equal("Implement IPC test", task.Name);
        Assert.Equal("tester", task.Role);

        MissionDto? updated = await client.GetMissionAsync(created.Id);
        Assert.NotNull(updated);
        MissionTaskDto persistedTask = Assert.Single(updated.Tasks);
        Assert.Equal(task.Id, persistedTask.Id);
        Assert.Equal(["tests/PocketPilot.Runtime.Tests/MissionIpcTests.cs"], persistedTask.WriteScope);
        Assert.Equal(["dotnet test"], persistedTask.RequiredChecks);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
