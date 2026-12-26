using System.Diagnostics;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Ipc;
using PocketPilot.Runtime.Orchestration;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionVerificationRuntimeTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pv-" + Guid.NewGuid().ToString("N")[..8]);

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
    public async Task CheckChangingCandidate_DoesNotRecordPassingEvidence()
    {
        string workspace = CreateGitWorkspace("candidate\n");
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = Path.Combine(_directory, "stale-check-data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        await using PocketPilotRuntime runtime = new(config, store, bus, new ApprovalManager(store, bus, 30), [new CompletingProvider()]);
        MissionDto mission = await runtime.CreateMissionAsync(new(workspace, "Check candidate", "Manual"));
        const string command = "git commit --allow-empty -m verify";
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new(mission.Id, "Implement", "implementer", RequiredChecks: [command]));
        await runtime.StartMissionTaskAsync(new(mission.Id, task.Id));
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(20));
        while (store.GetMission(mission.Id)!.Tasks.Single().Status == "Running") await Task.Delay(20, deadline.Token);
        await runtime.CreateMissionIntegrationCandidateAsync(mission.Id);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.RunMissionVerificationCheckAsync(new(mission.Id, command)));
        Assert.Contains("changed during verification", error.Message);
        Assert.Empty(store.GetMission(mission.Id)!.VerificationChecks);
        Assert.Contains(store.GetMission(mission.Id)!.Events, item => item.Kind == "VerificationStale");
    }

    [Fact]
    public async Task CandidateApproval_RequiresPassingChecksAndRejectsChangedCandidate()
    {
        string workspace = CreateGitWorkspace("candidate\n");
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = Path.Combine(_directory, "review-data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new CompletingProvider()]);
        MissionDto mission = await runtime.CreateMissionAsync(new(workspace, "Review candidate", "Manual"));
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new(mission.Id, "Implement", "implementer", RequiredChecks: ["test-command"]));
        await runtime.StartMissionTaskAsync(new(mission.Id, task.Id));
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(20));
        while (store.GetMission(mission.Id)!.Tasks.Single().Status == "Running") await Task.Delay(20, deadline.Token);
        MissionIntegrationCandidateDto integration = await runtime.CreateMissionIntegrationCandidateAsync(mission.Id);
        MissionCandidateDto candidate = (await runtime.GetMissionCandidateAsync(mission.Id))!;
        await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.RequestMissionCandidateApprovalAsync(new(mission.Id, candidate.CandidateId)));
        await runtime.RecordMissionVerificationCheckAsync(new(mission.Id, "test-command", "Passed", ExitCode: 0));
        Assert.True(await runtime.RequestMissionCandidateApprovalAsync(new(mission.Id, candidate.CandidateId)));
        Assert.False(await runtime.RequestMissionCandidateApprovalAsync(new(mission.Id, candidate.CandidateId)));
        PendingDecisionDto pending = Assert.Single(approvals.ListPending());
        await File.WriteAllTextAsync(Path.Combine(integration.WorkingDirectory!, "app.txt"), "changed");
        approvals.ResolveApproval(pending.Id, ApprovalDecision.Allow, "test");
        while (!store.GetMission(mission.Id)!.Events.Any(e => e.Kind == "CandidateReviewStale"))
            await Task.Delay(20, deadline.Token);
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
    public async Task RunPreparedCheck_ExecutesInReadyCandidateAndPersistsBoundedEvidence()
    {
        string workspace = CreateGitWorkspace("candidate for local check\n");
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = Path.Combine(_directory, "run-check-data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new CompletingProvider()]);
        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(workspace, "Run a prepared check", "Manual"));
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(
            mission.Id, "Prepare the candidate", "implementer", RequiredChecks: ["dotnet --version"]));
        await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, task.Id, "mock", UseWorktree: true));
        for (int index = 0; index < 100 && (await runtime.GetMissionAsync(mission.Id))!.Tasks.Single().Status != "Completed"; index++)
            await Task.Delay(20);
        await runtime.CreateMissionIntegrationCandidateAsync(mission.Id);

        MissionVerificationCheckDto check = await runtime.RunMissionVerificationCheckAsync(
            new RunMissionVerificationCheckRequest(mission.Id, "dotnet --version"));

        Assert.Equal("Passed", check.Status);
        Assert.Equal(0, check.ExitCode);
        Assert.NotEqual(Path.GetFullPath(workspace), check.WorkingDirectory);
        Assert.False(string.IsNullOrWhiteSpace(check.SanitizedOutput));
        Assert.True(check.SanitizedOutput!.Length <= MissionCheckCommandRunner.MaximumOutputCharacters);
        MissionDto stored = (await runtime.GetMissionAsync(mission.Id))!;
        Assert.Equal(check.Id, Assert.Single(stored.VerificationChecks).Id);
        Assert.Equal("VerificationRecorded", stored.Events.Last().Kind);
    }

    [Fact]
    public async Task RunPreparedCheck_RejectsCommandThatWasNotDeclaredOnAnyTask()
    {
        string workspace = CreateGitWorkspace("candidate for local check\n");
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = Path.Combine(_directory, "reject-check-data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new CompletingProvider()]);
        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(workspace, "Reject unprepared command", "Manual"));
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(
            mission.Id, "Prepare the candidate", "implementer", RequiredChecks: ["dotnet --version"]));
        await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, task.Id, "mock", UseWorktree: true));
        for (int index = 0; index < 100 && (await runtime.GetMissionAsync(mission.Id))!.Tasks.Single().Status != "Completed"; index++)
            await Task.Delay(20);
        await runtime.CreateMissionIntegrationCandidateAsync(mission.Id);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runtime.RunMissionVerificationCheckAsync(new RunMissionVerificationCheckRequest(mission.Id, "whoami")));

        Assert.Contains("exactly match", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty((await runtime.GetMissionAsync(mission.Id))!.VerificationChecks);
    }

    [Fact]
    public void CheckCommandParser_PreservesQuotedArgumentsWithoutShellExpansion()
    {
        IReadOnlyList<string> arguments = MissionCheckCommandRunner.ParseCommand("dotnet test \"Project With Space.csproj\" && whoami");

        Assert.Equal(new[] { "dotnet", "test", "Project With Space.csproj", "&&", "whoami" }, arguments);
        Assert.Throws<InvalidOperationException>(() => MissionCheckCommandRunner.ValidateExecutable("powershell.exe"));
        if (OperatingSystem.IsWindows())
            Assert.Throws<InvalidOperationException>(() => MissionCheckCommandRunner.ValidateExecutable("npm.cmd"));
    }

    [Fact]
    public void CheckEnvironmentScrubber_RemovesSecretsAndPreservesPathAndBuildSettings()
    {
        Dictionary<string, string?> environment = new(StringComparer.OrdinalIgnoreCase)
        {
            ["PATH"] = "native-tool-path",
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            ["SERVICE_API_KEY"] = "api-secret",
            ["GITHUB_TOKEN"] = "token-secret",
            ["CLIENT_SECRET"] = "client-secret",
            ["DB_PASSWORD"] = "password-secret",
            ["AWS_ACCESS_KEY_ID"] = "access-key-secret",
            ["AUTHORIZATION"] = "bearer-secret",
        };

        MissionCheckCommandRunner.RemoveSecretEnvironmentVariables(environment);

        Assert.Equal("native-tool-path", environment["PATH"]);
        Assert.Equal("1", environment["DOTNET_CLI_TELEMETRY_OPTOUT"]);
        Assert.DoesNotContain(environment.Keys, name => name.Contains("API_KEY", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(environment.Keys, name => name.Contains("TOKEN", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(environment.Keys, name => name.Contains("SECRET", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(environment.Keys, name => name.Contains("PASSWORD", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(environment.Keys, name => name.Contains("ACCESS_KEY", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(environment.Keys, name => name.Contains("AUTHORIZATION", StringComparison.OrdinalIgnoreCase));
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

    [Fact]
    public async Task Ipc_CancelsOnlyMatchingOperationWithoutBlockingOtherRequests()
    {
        string workspace = CreateGitWorkspace("local\n");
        string endpoint = OperatingSystem.IsWindows() ? $"pp-check-{Guid.NewGuid():N}" : Path.Combine(_directory, "c.sock");
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = Path.Combine(_directory, "ipc-cancel"), IpcEndpoint = endpoint };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        await using PocketPilotRuntime runtime = new(config, store, bus, new ApprovalManager(store, bus, 30), [new CompletingProvider()]);
        await using RuntimeIpcServer server = new(runtime, endpoint);
        await server.StartAsync();
        await using RuntimeIpcClient client = new(endpoint);
        string command = OperatingSystem.IsWindows() ? "node.exe -e \"setTimeout(() => {}, 15000)\"" : "sleep 15";
        var mission = await client.CreateMissionAsync(new(workspace, "Cancel check"));
        var task = await client.AddMissionTaskAsync(new(mission.Id, "Prepare", "implementer", RequiredChecks: [command]));
        await client.StartMissionTaskAsync(new(mission.Id, task.Id));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (store.GetMission(mission.Id)!.Tasks.Single().Status == "Running") await Task.Delay(20, deadline.Token);
        await client.CreateMissionIntegrationCandidateAsync(mission.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.RunMissionVerificationCheckAsync(new(mission.Id, command, CandidateId: "stale")));
        var run = client.RunMissionVerificationCheckAsync(new(mission.Id, command, OperationId: "current"));
        while (!runtime.IsMissionVerificationRunning(mission.Id, "current"))
        {
            if (run.IsCompleted) await run;
            await Task.Delay(20, deadline.Token);
        }
        Assert.False(await client.CancelMissionVerificationAsync(new(mission.Id, "other")).WaitAsync(TimeSpan.FromSeconds(4)));
        Assert.True(await client.CancelMissionVerificationAsync(new(mission.Id, "current")));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => run.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("cancelled", error.Message, StringComparison.OrdinalIgnoreCase);
        var updated = await client.GetMissionAsync(mission.Id);
        Assert.Empty(updated!.VerificationChecks);
        Assert.Equal("VerificationCancelled", updated.Events.Last().Kind);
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
