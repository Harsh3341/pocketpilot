using System.Diagnostics;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Ipc;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionVerificationRuntimeTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pp-mission-verification-runtime-" + Guid.NewGuid().ToString("N"));

    private sealed class CompletingProvider : IAgentProvider
    {
        public string Name => "mock";
        public Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "Candidate ready.", DateTimeOffset.UtcNow));
            return Task.CompletedTask;
        }
        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);
        public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default) => Task.FromResult<SavedSessionInfoDto?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task CandidateChange_MarksPreviouslyRecordedCheckAsStale()
    {
        string workspace = CreateGitWorkspace("candidate-one\n");
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = Path.Combine(_directory, "data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new CompletingProvider()]);
        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(workspace, "Verify a candidate"));
        await PrepareCandidateAsync(runtime, mission);

        MissionCandidateDto initial = (await runtime.GetMissionCandidateAsync(mission.Id))!;
        Assert.False(string.IsNullOrWhiteSpace(initial.Commit));
        MissionVerificationCheckDto check = await runtime.RecordMissionVerificationCheckAsync(new(
            mission.Id, "dotnet test", "Passed", ExitCode: 0, Output: "All tests passed."));
        Assert.Equal(initial.CandidateId, check.CandidateId);

        await File.WriteAllTextAsync(Path.Combine(workspace, "app.txt"), "candidate-two\n");
        MissionDto updated = (await runtime.GetMissionAsync(mission.Id))!;
        Assert.NotNull(updated.CurrentCandidate);
        Assert.NotEqual(check.CandidateId, updated.CurrentCandidate!.CandidateId);
        Assert.Equal(check.Id, Assert.Single(updated.VerificationChecks).Id);
    }

    [Fact]
    public async Task FailedUnstartedRetryDoesNotHideEstablishedCandidate()
    {
        string workspace = CreateGitWorkspace("main candidate\n");
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = Path.Combine(_directory, "target-data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new CompletingProvider()]);
        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(workspace, "Keep main candidate", "Manual"));
        MissionTaskDto first = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "First", "implementer"));
        await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, first.Id, "mock", UseWorktree: false));
        MissionCandidateDto established = (await runtime.GetMissionCandidateAsync(mission.Id))!;
        for (int index = 0; index < 50 && (await runtime.GetMissionAsync(mission.Id))!.Tasks.Single().Status != "Completed"; index++)
            await Task.Delay(20);
        MissionTaskDto second = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Second", "tester"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, second.Id, UseWorktree: true)));

        MissionDto updated = (await runtime.GetMissionAsync(mission.Id))!;
        Assert.Equal(established.CandidateId, updated.CurrentCandidate!.CandidateId);
    }

    [Fact]
    public async Task RecordVerification_RedactsCommandAndOutputAndCapsOutputLength()
    {
        string workspace = CreateGitWorkspace("candidate\n");
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = Path.Combine(_directory, "sanitize-data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new CompletingProvider()]);
        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(workspace, "Record verification"));
        await PrepareCandidateAsync(runtime, mission);
        string output = "api_key=output-secret\nAuthorization: Bearer output-bearer\nseparator=clear\n" + new string('x', 12_000);

        MissionVerificationCheckDto check = await runtime.RecordMissionVerificationCheckAsync(new(
            mission.Id, "tool --token=command-secret", "Failed", ExitCode: 1, Output: output));

        Assert.DoesNotContain("command-secret", check.Command, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", check.Command, StringComparison.Ordinal);
        Assert.DoesNotContain("output-secret", check.SanitizedOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("output-bearer", check.SanitizedOutput, StringComparison.Ordinal);
        Assert.True(check.SanitizedOutput!.Length <= 8192);
        Assert.True(check.SanitizedOutput.EndsWith("[output truncated]", StringComparison.Ordinal), check.SanitizedOutput[^30..]);
    }

    [Fact]
    public async Task NonGitMission_HasNoFingerprintAndCannotRecordCandidateEvidence()
    {
        string workspace = Path.Combine(_directory, "plain-workspace");
        Directory.CreateDirectory(workspace);
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = Path.Combine(_directory, "no-git-data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new CompletingProvider()]);
        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(workspace, "No Git"));

        Assert.Null(await runtime.GetMissionCandidateAsync(mission.Id));
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runtime.RecordMissionVerificationCheckAsync(new(mission.Id, "dotnet test", "Passed", ExitCode: 0)));
        Assert.Contains("Git-backed", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Ipc_RoundTripsCurrentCandidateAndVerificationEvidence()
    {
        string workspace = CreateGitWorkspace("ipc candidate\n");
        string endpoint = OperatingSystem.IsWindows()
            ? "pocketpilot-verification-test-" + Guid.NewGuid().ToString("N")
            : Path.Combine(_directory, "verification.sock");
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = Path.Combine(_directory, "ipc-data"), IpcEndpoint = endpoint };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new CompletingProvider()]);
        await using RuntimeIpcServer server = new(runtime, endpoint);
        await server.StartAsync();
        await using RuntimeIpcClient client = new(endpoint);

        MissionDto mission = await client.CreateMissionAsync(new CreateMissionRequest(workspace, "IPC verification"));
        MissionTaskDto task = await client.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Implement", "implementer"));
        await client.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, task.Id, "mock", UseWorktree: false));
        MissionCandidateDto candidate = (await client.GetMissionCandidateAsync(mission.Id))!;
        MissionVerificationCheckDto recorded = await client.RecordMissionVerificationCheckAsync(new(
            mission.Id, "dotnet test", "Passed", ExitCode: 0));
        MissionDto? fetched = await client.GetMissionAsync(mission.Id);

        Assert.Equal(candidate.CandidateId, recorded.CandidateId);
        Assert.Equal(candidate.CandidateId, fetched!.CurrentCandidate!.CandidateId);
        Assert.Equal(recorded.Id, Assert.Single(fetched.VerificationChecks).Id);
    }

    private string CreateGitWorkspace(string content)
    {
        string workspace = Path.Combine(_directory, "workspace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        RunGit(workspace, "init");
        RunGit(workspace, "config", "user.email", "test@pocketpilot.local");
        RunGit(workspace, "config", "user.name", "PocketPilotTest");
        File.WriteAllText(Path.Combine(workspace, "app.txt"), content);
        RunGit(workspace, "add", "app.txt");
        RunGit(workspace, "commit", "-m", "initial candidate");
        return workspace;
    }

    private async Task PrepareCandidateAsync(PocketPilotRuntime runtime, MissionDto mission)
    {
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Implement", "implementer"));
        await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, task.Id, "mock", UseWorktree: false));
        for (int index = 0; index < 50; index++)
        {
            if (await runtime.GetMissionCandidateAsync(mission.Id) is not null) return;
            await Task.Delay(20);
        }
        Assert.Fail("The main-workspace candidate was not available after task dispatch.");
    }

    private static string RunGit(string workingDirectory, params string[] args)
    {
        ProcessStartInfo start = new("git") { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in args) start.ArgumentList.Add(argument);
        using Process process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {error}");
        return output;
    }

    public void Dispose() { try { Directory.Delete(_directory, recursive: true); } catch { } }
}
