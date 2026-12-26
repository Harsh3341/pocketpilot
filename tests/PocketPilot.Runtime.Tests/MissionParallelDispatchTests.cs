using System.Diagnostics;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Approvals;
using PocketPilot.Runtime.Events;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionParallelDispatchTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pr-" + Guid.NewGuid().ToString("N")[..10]);

    [Fact]
    public void Slots_RejectOverlapUnknownScopeAndExcessWorkersAfterReopen()
    {
        using var initial = new SqliteSessionStore(_directory);
        Assert.Throws<ArgumentOutOfRangeException>(() => initial.CreateMission(_directory, "Too many", maxConcurrency: 5));
        var mission = initial.CreateMission(_directory, "Bounded", maxConcurrency: 2);
        using var store = new SqliteSessionStore(_directory);
        MissionAttemptDto Start(string path)
        {
            var task = store.AddMissionTask(new(mission.Id, path, "implementer", WriteScope: [path]));
            return store.StartMissionAttempt(mission.Id, task.Id, "mock", null, null, null);
        }
        Start("src");
        Assert.Throws<InvalidOperationException>(() => Start("src/file.txt"));
        Assert.Throws<InvalidOperationException>(() => Start("."));
        Start("tests");
        Assert.Throws<InvalidOperationException>(() => Start("docs"));
        Assert.Equal(2, store.GetMission(mission.Id)!.Tasks.Count(t => t.Status == "Running"));
    }

    private sealed class ParallelEditingProvider(bool collide = false) : IAgentProvider
    {
        private readonly TaskCompletionSource _bothSourcesStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _sourceTurns;

        public string Name => "parallel-test";

        public async Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
        {
            string taskName = context.Prompt.Split("[Task: ", 2, StringSplitOptions.None)[1].Split(" |", 2, StringSplitOptions.None)[0];
            if (taskName == "Alpha source" || taskName == "Beta source")
            {
                if (Interlocked.Increment(ref _sourceTurns) == 2) _bothSourcesStarted.TrySetResult();
                await _bothSourcesStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                string relativePath = collide
                    ? "shared/result.txt"
                    : taskName == "Alpha source" ? "alpha/result.txt" : "beta/result.txt";
                string filePath = Path.Combine(context.Session.Cwd, relativePath.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
                await File.WriteAllTextAsync(filePath, taskName + Environment.NewLine, ct);
            }
            else if (taskName == "Read both sources")
            {
                string alpha = await File.ReadAllTextAsync(Path.Combine(context.Session.Cwd, "alpha", "result.txt"), ct);
                string beta = await File.ReadAllTextAsync(Path.Combine(context.Session.Cwd, "beta", "result.txt"), ct);
                await File.WriteAllTextAsync(Path.Combine(context.Session.Cwd, "combined.txt"), alpha + beta, ct);
            }

            sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "Task complete.", DateTimeOffset.UtcNow));
        }

        public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);
        public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default) => Task.FromResult<SavedSessionInfoDto?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task AutoMission_OverlapsDisjointTasksThenRunsDependentReaderAndBuildsMergedCandidate()
    {
        string workspace = await CreateGitWorkspaceAsync("overlap");
        await using PocketPilotRuntime runtime = CreateRuntime(workspace, "overlap-data", new ParallelEditingProvider());
        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(workspace, "Build combined output", MaxConcurrency: 2));
        MissionTaskDto alpha = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Alpha source", "worker", WriteScope: ["alpha/"]));
        MissionTaskDto beta = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Beta source", "worker", WriteScope: ["beta/"]));
        MissionTaskDto combined = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Read both sources", "reviewer", DependsOn: [alpha.Id, beta.Id], WriteScope: ["combined.txt"]));

        await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, alpha.Id));
        MissionDto completed = await WaitForMissionAsync(runtime, mission.Id, item => item.Tasks.Single(task => task.Id == combined.Id).Status == "Completed");

        Assert.Equal(2, completed.MaxConcurrency);
        MissionTaskDto alphaDone = completed.Tasks.Single(task => task.Id == alpha.Id);
        MissionTaskDto betaDone = completed.Tasks.Single(task => task.Id == beta.Id);
        MissionTaskDto combinedDone = completed.Tasks.Single(task => task.Id == combined.Id);
        Assert.Equal("Completed", alphaDone.Status);
        Assert.Equal("Completed", betaDone.Status);
        Assert.Equal("Completed", combinedDone.Status);
        Assert.NotEqual(alphaDone.Attempts.Single().WorktreePath, betaDone.Attempts.Single().WorktreePath);
        Assert.NotEqual(alphaDone.Attempts.Single().WorktreePath, combinedDone.Attempts.Single().WorktreePath);
        Assert.NotEqual(betaDone.Attempts.Single().WorktreePath, combinedDone.Attempts.Single().WorktreePath);

        MissionIntegrationCandidateDto candidate = await runtime.CreateMissionIntegrationCandidateAsync(mission.Id);
        Assert.Equal("Ready", candidate.Status);
        string candidateDirectory = Assert.IsType<string>(candidate.WorkingDirectory);
        Assert.Equal("Alpha source" + Environment.NewLine, await File.ReadAllTextAsync(Path.Combine(candidateDirectory, "alpha", "result.txt")));
        Assert.Equal("Beta source" + Environment.NewLine, await File.ReadAllTextAsync(Path.Combine(candidateDirectory, "beta", "result.txt")));
        Assert.Equal("Alpha source" + Environment.NewLine + "Beta source" + Environment.NewLine,
            await File.ReadAllTextAsync(Path.Combine(candidateDirectory, "combined.txt")));
    }

    [Fact]
    public async Task IntegrationCandidate_BlocksSiblingActualPathCollisionAndPreservesSourceWorktrees()
    {
        string workspace = await CreateGitWorkspaceAsync("collision");
        await using PocketPilotRuntime runtime = CreateRuntime(workspace, "collision-data", new ParallelEditingProvider(collide: true));
        MissionDto mission = await runtime.CreateMissionAsync(new CreateMissionRequest(workspace, "Detect actual output collision", MaxConcurrency: 2));
        MissionTaskDto alpha = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Alpha source", "worker", WriteScope: ["alpha/"]));
        MissionTaskDto beta = await runtime.AddMissionTaskAsync(new AddMissionTaskRequest(mission.Id, "Beta source", "worker", WriteScope: ["beta/"]));

        await runtime.StartMissionTaskAsync(new StartMissionTaskRequest(mission.Id, alpha.Id));
        MissionDto completed = await WaitForMissionAsync(runtime, mission.Id, item => item.Tasks.All(task => task.Status == "Completed"));
        MissionTaskDto alphaDone = completed.Tasks.Single(task => task.Id == alpha.Id);
        MissionTaskDto betaDone = completed.Tasks.Single(task => task.Id == beta.Id);
        string alphaWorktree = Assert.IsType<string>(alphaDone.Attempts.Single().WorktreePath);
        string betaWorktree = Assert.IsType<string>(betaDone.Attempts.Single().WorktreePath);
        Assert.NotEqual(alphaWorktree, betaWorktree);

        MissionIntegrationCandidateDto candidate = await runtime.CreateMissionIntegrationCandidateAsync(mission.Id);
        Assert.Equal("Blocked", candidate.Status);
        Assert.Equal(2, completed.Events.Count(e => e.Kind == "WriteScopeExceeded"));
        Assert.Null(candidate.WorkingDirectory);
        Assert.Contains("shared/result.txt", candidate.Error, StringComparison.Ordinal);
        Assert.Contains("Alpha source", candidate.Error, StringComparison.Ordinal);
        Assert.Contains("Beta source", candidate.Error, StringComparison.Ordinal);
        Assert.Equal("Alpha source" + Environment.NewLine, await File.ReadAllTextAsync(Path.Combine(alphaWorktree, "shared", "result.txt")));
        Assert.Equal("Beta source" + Environment.NewLine, await File.ReadAllTextAsync(Path.Combine(betaWorktree, "shared", "result.txt")));
        Assert.True(Directory.Exists(alphaWorktree));
        Assert.True(Directory.Exists(betaWorktree));
    }

    private PocketPilotRuntime CreateRuntime(string workspace, string dataDirectory, IAgentProvider provider)
    {
        string dataPath = Path.Combine(_directory, dataDirectory);
        AppConfig config = new() { AllowedRoots = [workspace], DataDir = dataPath };
        SqliteSessionStore store = new(dataPath);
        RuntimeEventBus bus = new();
        ApprovalManager approvals = new(store, bus, 30);
        return new PocketPilotRuntime(config, store, bus, approvals, [provider]);
    }

    private async Task<string> CreateGitWorkspaceAsync(string name)
    {
        string workspace = Path.Combine(_directory, name);
        Directory.CreateDirectory(workspace);
        RunGit(workspace, "init");
        RunGit(workspace, "config", "user.email", "test@pocketpilot.local");
        RunGit(workspace, "config", "user.name", "PocketPilotTest");
        await File.WriteAllTextAsync(Path.Combine(workspace, "baseline.txt"), "baseline" + Environment.NewLine);
        RunGit(workspace, "add", "baseline.txt");
        RunGit(workspace, "commit", "-m", "baseline");
        return workspace;
    }

    private static async Task<MissionDto> WaitForMissionAsync(PocketPilotRuntime runtime, string missionId, Func<MissionDto, bool> condition)
    {
        for (int index = 0; index < 750; index++)
        {
            MissionDto? mission = await runtime.GetMissionAsync(missionId);
            if (mission is not null && condition(mission)) return mission;
            await Task.Delay(20);
        }
        return (await runtime.GetMissionAsync(missionId))!;
    }

    private static void RunGit(string workingDirectory, params string[] args)
    {
        ProcessStartInfo start = new("git") { WorkingDirectory = workingDirectory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in args) start.ArgumentList.Add(argument);
        using Process process = Process.Start(start)!;
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {error}");
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch { }
    }
}
