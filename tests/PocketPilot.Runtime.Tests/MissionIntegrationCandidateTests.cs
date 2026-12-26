using System.Diagnostics;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionIntegrationCandidateTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pi-" + Guid.NewGuid().ToString("N")[..8]);

    private sealed class FileEditingProvider : IAgentProvider
    {
        public string Name => "mock";

        public Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            File.WriteAllText(Path.Combine(context.Session.Cwd, "tracked.txt"), "updated by mission\n");
            File.WriteAllText(Path.Combine(context.Session.Cwd, "remove.txt"), "");
            File.Delete(Path.Combine(context.Session.Cwd, "remove.txt"));
            string newFile = Path.Combine(context.Session.Cwd, "src", "added.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(newFile)!);
            File.WriteAllText(newFile, "namespace Candidate;\npublic sealed class Added;\n");
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "Updated the mission files.", DateTimeOffset.UtcNow));
            return Task.CompletedTask;
        }

        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);
        public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default) => Task.FromResult<SavedSessionInfoDto?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StagingDirtyProvider : IAgentProvider
    {
        public string Name => "mock";
        public Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            RunGit(context.Session.Cwd, "add", "tracked.txt");
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "Recorded an existing dirty path.", DateTimeOffset.UtcNow));
            return Task.CompletedTask;
        }
        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);
        public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default) => Task.FromResult<SavedSessionInfoDto?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task IntegrationCandidate_CopiesCompletedOutputsToSeparateWorktreeAndPreservesCheckout()
    {
        string workspace = Path.Combine(_directory, "repo");
        Directory.CreateDirectory(workspace);
        RunGit(workspace, "init");
        RunGit(workspace, "config", "user.email", "test@pocketpilot.local");
        RunGit(workspace, "config", "user.name", "PocketPilotTest");
        await File.WriteAllTextAsync(Path.Combine(workspace, "tracked.txt"), "baseline\n");
        await File.WriteAllTextAsync(Path.Combine(workspace, "remove.txt"), "remove me\n");
        RunGit(workspace, "add", "tracked.txt", "remove.txt");
        RunGit(workspace, "commit", "-m", "baseline");

        AppConfig config = new() { AllowedRoots = [workspace], DataDir = Path.Combine(_directory, "data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new FileEditingProvider()]);

        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(workspace, "Prepare an integration candidate"));
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Edit source files", "implementer"));
        await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, task.Id, UseWorktree: true));

        MissionDto? completedMission = null;
        for (int index = 0; index < 150; index++)
        {
            completedMission = await runtime.GetMissionAsync(mission.Id);
            if (completedMission?.Tasks.Single().Status == "Completed") break;
            await Task.Delay(20);
        }
        Assert.Equal("Completed", completedMission?.Tasks.Single().Status);

        MissionIntegrationCandidateDto candidate = await runtime.CreateMissionIntegrationCandidateAsync(mission.Id);
        Assert.Equal("Ready", candidate.Status);
        string candidateDirectory = Assert.IsType<string>(candidate.WorkingDirectory);
        Assert.NotEqual(Path.GetFullPath(workspace), Path.GetFullPath(candidateDirectory));
        Assert.Contains(candidate.Files, file => file.Path == "tracked.txt" && file.Status == "M");
        Assert.Contains(candidate.Files, file => file.Path == "src/added.cs" && file.Status == "A");
        Assert.Contains(candidate.Files, file => file.Path == "remove.txt" && file.Status == "D");
        Assert.Equal("updated by mission\n", await File.ReadAllTextAsync(Path.Combine(candidateDirectory, "tracked.txt")));
        Assert.True(File.Exists(Path.Combine(candidateDirectory, "src", "added.cs")));
        Assert.False(File.Exists(Path.Combine(candidateDirectory, "remove.txt")));

        Assert.Equal("baseline\n", await File.ReadAllTextAsync(Path.Combine(workspace, "tracked.txt")));
        Assert.False(File.Exists(Path.Combine(workspace, "src", "added.cs")));
        Assert.Equal("remove me\n", await File.ReadAllTextAsync(Path.Combine(workspace, "remove.txt")));
        Assert.Equal(candidate.WorkingDirectory, (await runtime.GetMissionAsync(mission.Id))?.IntegrationCandidate?.WorkingDirectory);
        Assert.Equal("IntegrationCandidate", (await runtime.GetMissionCandidateAsync(mission.Id))?.ExecutionTarget);

        await File.WriteAllTextAsync(Path.Combine(candidateDirectory, "review-only.txt"), "must not be omitted from review inventory");
        MissionIntegrationCandidateDto refreshed = await runtime.CreateMissionIntegrationCandidateAsync(mission.Id);
        Assert.Equal("Ready", refreshed.Status);
        Assert.NotEqual(candidateDirectory, refreshed.WorkingDirectory);
        Assert.DoesNotContain(refreshed.Files, file => file.Path == "review-only.txt");
        Assert.Contains((await runtime.GetMissionAsync(mission.Id))!.Events, item => item.Kind == "IntegrationCandidateStale");
    }

    [Fact]
    public async Task ApprovedCandidate_AppliesOnlyAfterFreshApprovalAndCleanBaseline()
    {
        string workspace = Path.Combine(_directory, "apply-repo");
        Directory.CreateDirectory(workspace);
        RunGit(workspace, "init");
        RunGit(workspace, "config", "user.email", "test@pocketpilot.local");
        RunGit(workspace, "config", "user.name", "PocketPilotTest");
        await File.WriteAllTextAsync(Path.Combine(workspace, "tracked.txt"), "baseline\n");
        RunGit(workspace, "add", "tracked.txt");
        RunGit(workspace, "commit", "-m", "baseline");
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = Path.Combine(_directory, "apply-data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new FileEditingProvider()]);
        MissionDto mission = await runtime.CreateMissionAsync(new(workspace, "Apply reviewed output", "Manual"));
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new(mission.Id, "Edit source", "implementer", RequiredChecks: ["check"]));
        await runtime.StartMissionTaskAsync(new(mission.Id, task.Id));
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(20));
        while (store.GetMission(mission.Id)!.Tasks.Single().Status == "Running") await Task.Delay(20, deadline.Token);
        MissionIntegrationCandidateDto integration = await runtime.CreateMissionIntegrationCandidateAsync(mission.Id);
        MissionCandidateDto candidate = (await runtime.GetMissionCandidateAsync(mission.Id))!;
        await runtime.RecordMissionVerificationCheckAsync(new(mission.Id, "check", "Passed", ExitCode: 0));
        Assert.True(await runtime.RequestMissionCandidateApprovalAsync(new(mission.Id, candidate.CandidateId)));
        PendingDecisionDto pending = Assert.Single(approvals.ListPending());
        approvals.ResolveApproval(pending.Id, ApprovalDecision.Allow, "test");
        while (!store.GetMission(mission.Id)!.Events.Any(e => e.Kind == "CandidateApplyAuthorization"))
            await Task.Delay(20, deadline.Token);
        await File.WriteAllTextAsync(Path.Combine(workspace, "unrelated.txt"), "local edit\n");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runtime.ApplyMissionCandidateAsync(new(mission.Id, candidate.CandidateId)));
        Assert.Equal("baseline\n", await File.ReadAllTextAsync(Path.Combine(workspace, "tracked.txt")));
        File.Delete(Path.Combine(workspace, "unrelated.txt"));
        Assert.True(await runtime.ApplyMissionCandidateAsync(new(mission.Id, candidate.CandidateId)));
        Assert.Equal("updated by mission\n", await File.ReadAllTextAsync(Path.Combine(workspace, "tracked.txt")));
        Assert.True(File.Exists(Path.Combine(workspace, "src", "added.cs")));
        Assert.False(File.Exists(Path.Combine(workspace, "remove.txt")));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runtime.ApplyMissionCandidateAsync(new(mission.Id, candidate.CandidateId)));
    }

    [Fact]
    public async Task ConcurrentIntegrationRequests_ReuseOneCandidateWorktree()
    {
        string workspace = Path.Combine(_directory, "concurrent-repo");
        Directory.CreateDirectory(workspace);
        RunGit(workspace, "init");
        RunGit(workspace, "config", "user.email", "test@pocketpilot.local");
        RunGit(workspace, "config", "user.name", "PocketPilotTest");
        await File.WriteAllTextAsync(Path.Combine(workspace, "tracked.txt"), "baseline\n");
        RunGit(workspace, "add", "tracked.txt");
        RunGit(workspace, "commit", "-m", "baseline");

        AppConfig config = new() { AllowedRoots = [workspace], DataDir = Path.Combine(_directory, "concurrent-data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new FileEditingProvider()]);
        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(workspace, "Build candidate once"));
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Edit source", "implementer"));
        await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, task.Id, UseWorktree: true));
        for (int index = 0; index < 150 && (await runtime.GetMissionAsync(mission.Id))!.Tasks.Single().Status != "Completed"; index++)
            await Task.Delay(20);

        MissionIntegrationCandidateDto[] candidates = await Task.WhenAll(
            runtime.CreateMissionIntegrationCandidateAsync(mission.Id),
            runtime.CreateMissionIntegrationCandidateAsync(mission.Id));

        Assert.Equal(candidates[0].WorkingDirectory, candidates[1].WorkingDirectory);
        Assert.Equal(3, (await runtime.ListWorktreesAsync(workspace)).Count);
    }

    [Fact]
    public void StartupRecovery_BlocksInterruptedPreparingCandidateAndRecordsEvent()
    {
        string workspace = Path.Combine(_directory, "recovery-workspace");
        Directory.CreateDirectory(workspace);
        string dataDirectory = Path.Combine(_directory, "recovery-data");
        AppConfig config = new() { AllowedRoots = [workspace], DataDir = dataDirectory };
        string missionId;
        using (SqliteSessionStore initial = new(dataDirectory))
        {
            MissionDto mission = initial.CreateMission(workspace, "Recover candidate assembly", "Auto", null);
            missionId = mission.Id;
            initial.SetMissionIntegrationCandidate(new MissionIntegrationCandidateDto(
                mission.Id, Path.Combine(workspace, ".pocketpilot-worktrees", "candidate-in-progress"), "Preparing",
                DateTimeOffset.UtcNow, []));
        }

        using SqliteSessionStore restarted = new(dataDirectory);
        restarted.RecoverInterruptedState();
        MissionIntegrationCandidateDto recovered = restarted.GetMission(missionId)!.IntegrationCandidate!;

        Assert.Equal("Blocked", recovered.Status);
        Assert.Contains("Runtime restarted", recovered.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(restarted.GetMission(missionId)!.Events, item => item.Kind == "IntegrationCandidateBlocked");
    }

    [Fact]
    public async Task MainWorkspaceIntegrationCandidate_BlocksPreExistingDirtyPathWithoutChangingItsContent()
    {
        string workspace = Path.Combine(_directory, "dirty-repo");
        Directory.CreateDirectory(workspace);
        RunGit(workspace, "init");
        RunGit(workspace, "config", "user.email", "test@pocketpilot.local");
        RunGit(workspace, "config", "user.name", "PocketPilotTest");
        await File.WriteAllTextAsync(Path.Combine(workspace, "tracked.txt"), "baseline\n");
        RunGit(workspace, "add", "tracked.txt");
        RunGit(workspace, "commit", "-m", "baseline");
        const string dirtyContent = "user's pre-existing dirty content\n";
        await File.WriteAllTextAsync(Path.Combine(workspace, "tracked.txt"), dirtyContent);

        AppConfig config = new() { AllowedRoots = [workspace], DataDir = Path.Combine(_directory, "dirty-data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new StagingDirtyProvider()]);

        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(workspace, "Preserve pre-existing edits"));
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Inspect changed files", "implementer"));
        await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, task.Id, UseWorktree: false));

        MissionDto? completedMission = null;
        for (int index = 0; index < 150; index++)
        {
            completedMission = await runtime.GetMissionAsync(mission.Id);
            if (completedMission?.Tasks.Single().Status == "Completed") break;
            await Task.Delay(20);
        }
        Assert.Equal("Completed", completedMission?.Tasks.Single().Status);
        Assert.Contains(completedMission!.BaselineChanges, change => change.Path == "tracked.txt");
        Assert.Contains(completedMission.Tasks.Single().Attempts.Single().ChangedFiles, file => file.Path == "tracked.txt");

        MissionIntegrationCandidateDto candidate = await runtime.CreateMissionIntegrationCandidateAsync(mission.Id);
        Assert.Equal("Blocked", candidate.Status);
        Assert.Null(candidate.WorkingDirectory);
        Assert.Contains("tracked.txt", candidate.Error, StringComparison.Ordinal);
        Assert.Equal(dirtyContent, await File.ReadAllTextAsync(Path.Combine(workspace, "tracked.txt")));
        Assert.False(Directory.Exists(Path.Combine(workspace, ".pocketpilot-worktrees")));
        Assert.Null(await runtime.GetMissionCandidateAsync(mission.Id));
    }

    private static void RunGit(string workingDirectory, params string[] args)
    {
        ProcessStartInfo start = new("git") { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in args) start.ArgumentList.Add(argument);
        using Process process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {error}");
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch { }
    }
}
