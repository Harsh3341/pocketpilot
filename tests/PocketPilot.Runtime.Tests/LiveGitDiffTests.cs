using System.Diagnostics;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime.Events;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Covers live Git status notifications and commit history inspection.
/// The tests verify a file edit reaches the workspace watcher and that recent commits and diffs are available from a temporary repository.
/// These checks connect filesystem changes to the Git views exposed by the runtime.
/// </summary>
public sealed class LiveGitDiffTests : IDisposable
{
    private readonly string _repoDir;
    /// <summary>
    /// Creates the temporary repository watched by the live Git diff tests.
    /// The watcher and commit queries operate only on this fixture repository.
    /// </summary>
    public LiveGitDiffTests()
    {
        _repoDir = Path.Combine(Path.GetTempPath(), $"pp-gitwatch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_repoDir);
    }
    /// <summary>
    /// Releases the temporary files and resources owned by this test fixture.
    /// </summary>
    public void Dispose()
    {
        try { Directory.Delete(_repoDir, recursive: true); } catch { }
    }
    /// <summary>
    /// Verifies WorkspaceWatcher EmitsGitStatusChanged WhenFileModified.
    /// </summary>
    [Fact]
    public async Task WorkspaceWatcher_EmitsGitStatusChanged_WhenFileModified()
    {
        RunGit("init");
        RunGit("config user.email test@pocketpilot.local");
        RunGit("config user.name PocketPilotTest");
        File.WriteAllText(Path.Combine(_repoDir, "hello.txt"), "v1\n");
        RunGit("add .");
        RunGit("commit -m \"initial\"");

        AppConfig config = new() { AllowedRoots = [_repoDir], DataDir = Path.Combine(_repoDir, ".data") };
        WorkspaceFileGitService git = new(config);
        RuntimeEventBus bus = new();

        using WorkspaceWatcher watcher = new(git, bus, debounceMs: 120);
        watcher.Watch(_repoDir);

        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(8));
        Task<GitStatusChangedEvent?> waitEvent = Task.Run(async () =>
        {
            await foreach (RuntimeEvent ev in bus.SubscribeAsync(null, cts.Token))
            {
                if (ev is GitStatusChangedEvent gitEv && gitEv.Status.Changes.Any(c => c.Path == "hello.txt"))
                    return gitEv;
            }
            return null;
        }, cts.Token);

        await Task.Delay(150);
        await File.WriteAllTextAsync(Path.Combine(_repoDir, "hello.txt"), "v1\nv2\n");

        GitStatusChangedEvent? received = await waitEvent;
        Assert.NotNull(received);
        Assert.True(received!.Status.IsGitRepo);
        Assert.Contains(received.Status.Changes, c => c.Path == "hello.txt");
    }
    /// <summary>
    /// Verifies ListRecentCommits AndCommitDiff WorkInGitRepo.
    /// </summary>
    [Fact]
    public async Task ListRecentCommits_AndCommitDiff_WorkInGitRepo()
    {
        RunGit("init");
        RunGit("config user.email test@pocketpilot.local");
        RunGit("config user.name PocketPilotTest");
        File.WriteAllText(Path.Combine(_repoDir, "app.txt"), "line1\n");
        RunGit("add .");
        RunGit("commit -m \"first commit\"");

        File.WriteAllText(Path.Combine(_repoDir, "app.txt"), "line1\nline2\n");
        RunGit("add .");
        RunGit("commit -m \"second commit\"");

        AppConfig config = new() { AllowedRoots = [_repoDir], DataDir = Path.Combine(_repoDir, ".data") };
        WorkspaceFileGitService git = new(config);

        IReadOnlyList<GitCommitSummaryDto> commits = await git.ListRecentCommitsAsync(_repoDir, 10);
        Assert.Equal(2, commits.Count);
        Assert.Equal("second commit", commits[0].Subject);

        GitFileDiffDto diff = await git.GetGitFileDiffAsync(_repoDir, "app.txt", $"{commits[0].Sha}^", commits[0].Sha);
        Assert.Equal("line1\n", diff.OriginalContent);
        Assert.Equal("line1\nline2\n", diff.ModifiedContent);
    }

    private void RunGit(string args)
    {
        using Process p = Process.Start(new ProcessStartInfo("git", args)
        {
            WorkingDirectory = _repoDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        p.WaitForExit();
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"git {args} failed: {p.StandardError.ReadToEnd()}");
    }
}
