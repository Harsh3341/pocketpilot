using System.Diagnostics;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionBaselineTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pp-mission-baseline-" + Guid.NewGuid().ToString("N"));

    private sealed class CompletingProvider : IAgentProvider
    {
        public string Name => "mock";
        public Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "Done.", DateTimeOffset.UtcNow));
            return Task.CompletedTask;
        }
        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);
        public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default) => Task.FromResult<SavedSessionInfoDto?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task PausedMission_RejectsStartingPendingTaskUntilResumed()
    {
        string workspace = Path.Combine(_directory, "paused-workspace");
        Directory.CreateDirectory(workspace);
        AppConfig config = new() { AllowedRoots = [_directory], DataDir = Path.Combine(_directory, "paused-data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        await using PocketPilotRuntime runtime = new(config, store, bus, new ApprovalManager(store, bus, 30), [new CompletingProvider()]);
        MissionDto mission = await runtime.CreateMissionAsync(new(workspace, "Pause before start", "Manual"));
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new(mission.Id, "Implement", "implementer"));
        await runtime.PauseMissionAsync(new(mission.Id));
        await runtime.AddMissionTaskAsync(new(mission.Id, "Document", "writer"));
        Assert.Equal("Paused", (await runtime.GetMissionAsync(mission.Id))!.Status);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runtime.StartMissionTaskAsync(new(mission.Id, task.Id, UseWorktree: false)));
        Assert.Contains("paused", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Pending", (await runtime.GetMissionAsync(mission.Id))!.Tasks.Single(item => item.Id == task.Id).Status);
        await runtime.ResumeMissionAsync(new(mission.Id));
        await runtime.StartMissionTaskAsync(new(mission.Id, task.Id, UseWorktree: false));
    }

    [Fact]
    public async Task CapturedBaseline_PersistsHeadAndPreExistingPathsWithoutChangingWorkspace()
    {
        string repo = Path.Combine(_directory, "repo");
        Directory.CreateDirectory(repo);
        RunGit(repo, "init");
        RunGit(repo, "config", "user.email", "test@pocketpilot.local");
        RunGit(repo, "config", "user.name", "PocketPilotTest");
        string tracked = Path.Combine(repo, "tracked.txt");
        await File.WriteAllTextAsync(tracked, "committed\n");
        RunGit(repo, "add", "tracked.txt");
        RunGit(repo, "commit", "-m", "initial");
        string head = RunGit(repo, "rev-parse", "HEAD").Trim();

        await File.WriteAllTextAsync(tracked, "committed\nlocal edit\n");
        string untracked = Path.Combine(repo, "local-notes.txt");
        await File.WriteAllTextAsync(untracked, "keep this\n");

        AppConfig config = new() { AllowedRoots = [repo], DataDir = Path.Combine(_directory, "data") };
        WorkspaceFileGitService git = new(config);
        MissionBaselineDto baseline = await git.CaptureMissionBaselineAsync(repo);

        Assert.Equal(head, baseline.BaseCommit);
        Assert.Contains(baseline.PreExistingChanges, item => item.Path == "tracked.txt");
        Assert.Contains(baseline.PreExistingChanges, item => item.Path == "local-notes.txt" && item.Status == "A");
        Assert.Equal("committed\nlocal edit\n", await File.ReadAllTextAsync(tracked));
        Assert.Equal("keep this\n", await File.ReadAllTextAsync(untracked));

        using SqliteSessionStore store = new(Path.Combine(_directory, "data"));
        MissionDto mission = store.CreateMission(repo, "Continue work");
        MissionDto stored = store.SetMissionBaseline(mission.Id, baseline);
        Assert.Equal(head, stored.BaseCommit);
        Assert.NotNull(stored.BaselineCapturedAt);
        Assert.Contains(stored.BaselineChanges, item => item.Path == "local-notes.txt");

        MissionBaselineDto ignoredSecondCapture = new(null, []);
        MissionDto unchanged = store.SetMissionBaseline(mission.Id, ignoredSecondCapture);
        Assert.Equal(head, unchanged.BaseCommit);
        Assert.Equal(stored.BaselineChanges, unchanged.BaselineChanges);
        Assert.Equal(2, unchanged.BaselineChanges.Count);
    }

    [Fact]
    public async Task FirstWorktree_IsBasedOnPinnedCommitAndLeavesPreExistingEditsInMainCheckout()
    {
        string repo = Path.Combine(_directory, "worktree-repo");
        Directory.CreateDirectory(repo);
        RunGit(repo, "init");
        RunGit(repo, "config", "user.email", "test@pocketpilot.local");
        RunGit(repo, "config", "user.name", "PocketPilotTest");
        string tracked = Path.Combine(repo, "tracked.txt");
        await File.WriteAllTextAsync(tracked, "committed\n");
        RunGit(repo, "add", "tracked.txt");
        RunGit(repo, "commit", "-m", "initial");
        string head = RunGit(repo, "rev-parse", "HEAD").Trim();
        await File.WriteAllTextAsync(tracked, "committed\nlocal edit\n");
        string untracked = Path.Combine(repo, "local-notes.txt");
        await File.WriteAllTextAsync(untracked, "keep this\n");

        AppConfig config = new() { AllowedRoots = [repo], DataDir = Path.Combine(_directory, "runtime-data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new CompletingProvider()]);
        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(repo, "Implement the task"));
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Implement", "implementer"));
        MissionAttemptDto attempt = await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, task.Id, UseWorktree: true));

        MissionDto afterStart = (await runtime.GetMissionAsync(mission.Id))!;
        Assert.Equal(head, afterStart.BaseCommit);
        string worktreePath = Assert.Single(afterStart.Tasks).Attempts.Single(item => item.Id == attempt.Id).WorktreePath!;
        Assert.False(string.IsNullOrWhiteSpace(worktreePath));
        Assert.Equal("committed\n", (await File.ReadAllTextAsync(Path.Combine(worktreePath, "tracked.txt"))).Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(worktreePath, "local-notes.txt")));
        Assert.Equal("committed\nlocal edit\n", await File.ReadAllTextAsync(tracked));
        Assert.Equal("keep this\n", await File.ReadAllTextAsync(untracked));
    }

    [Fact]
    public async Task WorktreeRequestWithoutGitExplainsTheExplicitMainWorkspaceFallback()
    {
        string workspace = Path.Combine(_directory, "plain-workspace");
        Directory.CreateDirectory(workspace);
        AppConfig config = new() { AllowedRoots = [workspace], DataDir = Path.Combine(_directory, "no-git-data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new CompletingProvider()]);
        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(workspace, "Run without Git"));
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Implement", "implementer"));

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, task.Id, UseWorktree: true)));

        Assert.Contains("main-workspace execution", error.Message, StringComparison.OrdinalIgnoreCase);
        MissionDto stored = (await runtime.GetMissionAsync(mission.Id))!;
        Assert.NotNull(stored.BaselineCapturedAt);
        Assert.Null(stored.BaseCommit);
        Assert.Equal("Failed", Assert.Single(stored.Tasks).Status);
        Assert.Contains(stored.Events, item => item.Kind == "TaskFailed" && item.TaskId == task.Id);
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

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch { }
    }
}
