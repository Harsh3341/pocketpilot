using System.Diagnostics;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionAttemptChangedFileRuntimeTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pp-attempt-changed-files-" + Guid.NewGuid().ToString("N"));

    private sealed class WritingProvider : IAgentProvider
    {
        private readonly bool _commitChanges;

        public WritingProvider(bool commitChanges = false) => _commitChanges = commitChanges;

        public string Name => "mock";

        public Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            string newFile = Path.Combine(context.Session.Cwd, "src", "new-file.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(newFile)!);
            File.WriteAllText(newFile, "namespace Fixture;\npublic sealed class AddedFile;\n");
            RunGit(context.Session.Cwd, "add", "tracked.txt");
            if (_commitChanges)
            {
                RunGit(context.Session.Cwd, "add", "src/new-file.cs");
                RunGit(context.Session.Cwd, "commit", "-m", "provider committed mission changes");
            }
            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "Added a source file.", DateTimeOffset.UtcNow));
            return Task.CompletedTask;
        }

        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);
        public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default) => Task.FromResult<SavedSessionInfoDto?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task CompletedAttempt_PersistsOnlyFilesChangedDuringItsExecution()
    {
        string workspace = Path.Combine(_directory, "repo");
        Directory.CreateDirectory(workspace);
        RunGit(workspace, "init");
        RunGit(workspace, "config", "user.email", "test@pocketpilot.local");
        RunGit(workspace, "config", "user.name", "PocketPilotTest");
        await File.WriteAllTextAsync(Path.Combine(workspace, "tracked.txt"), "committed\n");
        RunGit(workspace, "add", "tracked.txt");
        RunGit(workspace, "commit", "-m", "initial");
        await File.WriteAllTextAsync(Path.Combine(workspace, "tracked.txt"), "pre-existing local edit\n");

        AppConfig config = new() { AllowedRoots = [workspace], DataDir = Path.Combine(_directory, "data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new WritingProvider()]);

        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(workspace, "Add a new file"));
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Write new source", "implementer"));
        // Exercise changed-file attribution independently from Git's worktree support,
        // which is covered by the dedicated worktree tests.
        MissionAttemptDto started = await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, task.Id, UseWorktree: false));

        MissionDto? current = null;
        for (int index = 0; index < 100; index++)
        {
            current = await runtime.GetMissionAsync(mission.Id);
            MissionAttemptDto attempt = Assert.Single(Assert.Single(current!.Tasks).Attempts);
            if (attempt.Status == "Completed" && attempt.ChangedFiles.Count > 0) break;
            await Task.Delay(20);
        }

        MissionAttemptDto completed = Assert.Single(Assert.Single(current!.Tasks).Attempts);
        Assert.Equal(started.Id, completed.Id);
        MissionAttemptFileDto newFile = Assert.Single(completed.ChangedFiles.Where(file => file.Path == "src/new-file.cs"));
        Assert.Equal("src/new-file.cs", newFile.Path);
        Assert.Equal("A", newFile.Status);
        Assert.Null(newFile.Additions);
        Assert.Null(newFile.Deletions);
        MissionAttemptFileDto stagedFile = Assert.Single(completed.ChangedFiles.Where(file => file.Path == "tracked.txt"));
        Assert.Equal("M", stagedFile.Status);
        Assert.Equal("pre-existing local edit\n", await File.ReadAllTextAsync(Path.Combine(workspace, "tracked.txt")));
    }

    [Fact]
    public async Task CompletedAttempt_PersistsFilesCommittedDuringItsExecution()
    {
        string workspace = Path.Combine(_directory, "committed-repo");
        Directory.CreateDirectory(workspace);
        RunGit(workspace, "init");
        RunGit(workspace, "config", "user.email", "test@pocketpilot.local");
        RunGit(workspace, "config", "user.name", "PocketPilotTest");
        await File.WriteAllTextAsync(Path.Combine(workspace, "tracked.txt"), "committed\n");
        RunGit(workspace, "add", "tracked.txt");
        RunGit(workspace, "commit", "-m", "initial");

        AppConfig config = new() { AllowedRoots = [workspace], DataDir = Path.Combine(_directory, "committed-data") };
        using SqliteSessionStore store = new(config.DataDir);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new WritingProvider(commitChanges: true)]);

        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(workspace, "Commit a new source file"));
        MissionTaskDto task = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Write and commit source", "implementer"));
        MissionAttemptDto started = await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, task.Id, UseWorktree: false));

        MissionDto? current = null;
        for (int index = 0; index < 100; index++)
        {
            current = await runtime.GetMissionAsync(mission.Id);
            MissionAttemptDto attempt = Assert.Single(Assert.Single(current!.Tasks).Attempts);
            if (attempt.Status == "Completed" && attempt.ChangedFiles.Count > 0) break;
            await Task.Delay(20);
        }

        MissionAttemptDto completed = Assert.Single(Assert.Single(current!.Tasks).Attempts);
        Assert.Equal(started.Id, completed.Id);
        MissionAttemptFileDto newFile = Assert.Single(completed.ChangedFiles.Where(file => file.Path == "src/new-file.cs"));
        Assert.Equal("A", newFile.Status);
        Assert.True(File.Exists(Path.Combine(workspace, "src", "new-file.cs")));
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
