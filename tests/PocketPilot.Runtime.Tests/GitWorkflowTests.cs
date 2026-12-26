using System.Diagnostics;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Exercises workspace Git staging, commit, and status against temporary repositories.
/// The cases include staged-state transitions and branch/file metadata for clean, untracked, and detached states.
/// This protects the repository explorer's view of Git state across common conditions.
/// </summary>
public sealed class GitWorkflowTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppConfig _config;
    private readonly WorkspaceFileGitService _service;

    [Fact]
    public async Task MissionReviewContext_IncludesCommittedAndNewFiles()
    {
        RunGit(_tempDir, "init");
        RunGit(_tempDir, "config", "user.email", "test@example.com");
        RunGit(_tempDir, "config", "user.name", "Test User");
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "existing.txt"), "before");
        RunGit(_tempDir, "add", "existing.txt");
        RunGit(_tempDir, "commit", "-m", "base");
        string baseline = (await _service.GetCandidateFingerprintAsync(_tempDir)).Commit!;
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "existing.txt"), "after");
        RunGit(_tempDir, "add", "existing.txt");
        RunGit(_tempDir, "commit", "-m", "change");
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "new.txt"), "new content");
        MissionDto mission = new("mission", _tempDir, "Implement feature", "Running", "Auto",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, [], BaseCommit: baseline)
        {
            IntegrationCandidate = new("mission", _tempDir, "Ready", DateTimeOffset.UtcNow,
                [new("existing.txt", "M"), new("new.txt", "A")])
        };
        string context = await new PocketPilot.Runtime.Orchestration.MissionReviewContext(_service).BuildAsync(mission);
        Assert.Contains("before", context);
        Assert.Contains("after", context);
        Assert.Contains("new content", context);
        Assert.Contains("Coverage: 2 of 2", context);
        await File.WriteAllTextAsync(Path.Combine(_tempDir, "new.txt"), new string('x', 4000));
        string secondPage = await new PocketPilot.Runtime.Orchestration.MissionReviewContext(_service)
            .BuildAsync(mission, maxChars: 1024, page: 2);
        Assert.Contains("Review page 2 of", secondPage);
        Assert.True(secondPage.Length <= 1024);
    }
    /// <summary>
    /// Creates an isolated repository root and configures the workspace Git service.
    /// Git mutations in these tests therefore cannot affect the user's repository.
    /// </summary>
    public GitWorkflowTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "pp-git-wf-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_tempDir);
        _config = new AppConfig
        {
            AllowedRoots = [_tempDir],
            DataDir = Path.Combine(_tempDir, ".data"),
        };
        _service = new WorkspaceFileGitService(_config);
    }
    /// <summary>
    /// Verifies StageUnstageAndCommit UpdatesIsStagedAndCreatesCommit.
    /// </summary>
    [Fact]
    public async Task StageUnstageAndCommit_UpdatesIsStagedAndCreatesCommit()
    {
        RunGit(_tempDir, "init");
        RunGit(_tempDir, "config", "user.email", "test@example.com");
        RunGit(_tempDir, "config", "user.name", "Test User");

        string filePath = Path.Combine(_tempDir, "hello.txt");
        await File.WriteAllTextAsync(filePath, "v1\n");
        FileEntryDto listedFile = Assert.Single(_service.ListDirectory(_tempDir), entry => entry.Name == "hello.txt");
        Assert.Equal("hello.txt", listedFile.RelativePath);
        RunGit(_tempDir, "add", "hello.txt");
        RunGit(_tempDir, "commit", "-m", "initial");

        await File.WriteAllTextAsync(filePath, "v2\n");
        GitStatusDto unstaged = await _service.GetGitStatusAsync(_tempDir);
        Assert.Single(unstaged.Changes);
        Assert.False(unstaged.Changes[0].IsStaged);

        GitStatusDto staged = await _service.StageFilesAsync(_tempDir, ["hello.txt"]);
        Assert.Single(staged.Changes);
        Assert.True(staged.Changes[0].IsStaged);

        GitStatusDto unstagedAgain = await _service.UnstageFilesAsync(_tempDir, ["hello.txt"]);
        Assert.Single(unstagedAgain.Changes);
        Assert.False(unstagedAgain.Changes[0].IsStaged);

        GitCommitResultDto commit = await _service.CommitAsync(_tempDir, "update hello", stageAll: true);
        Assert.True(commit.Ok);
        Assert.False(string.IsNullOrWhiteSpace(commit.CommitSha));

        GitStatusDto afterCommit = await _service.GetGitStatusAsync(_tempDir);
        Assert.Empty(afterCommit.Changes);

        IReadOnlyList<GitCommitSummaryDto> commits = await _service.ListRecentCommitsAsync(_tempDir, 5);
        Assert.Equal(2, commits.Count);
        Assert.Equal("update hello", commits[0].Subject);
    }

    [Fact]
    public async Task StatusPreservesBranchAndStatsAcrossCleanUntrackedAndDetachedStates()
    {
        Assert.False((await _service.GetGitStatusAsync(_tempDir)).IsGitRepo);
        RunGit(_tempDir, "init", "-b", "test-main");
        RunGit(_tempDir, "config", "user.email", "test@example.com");
        RunGit(_tempDir, "config", "user.name", "Test User");

        GitStatusDto unborn = await _service.GetGitStatusAsync(_tempDir);
        Assert.True(unborn.IsGitRepo);
        Assert.Equal("HEAD", unborn.Branch);
        Assert.Empty(unborn.Changes);

        string tracked = Path.Combine(_tempDir, "tracked.txt");
        await File.WriteAllTextAsync(tracked, "first\n");
        RunGit(_tempDir, "add", "tracked.txt");
        RunGit(_tempDir, "commit", "-m", "initial");
        RunGit(_tempDir, "update-ref", "refs/remotes/origin/test-main", "HEAD");
        RunGit(_tempDir, "config", "branch.test-main.remote", "origin");
        RunGit(_tempDir, "config", "branch.test-main.merge", "refs/heads/test-main");
        RunGit(_tempDir, "config", "remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*");

        GitStatusDto clean = await _service.GetGitStatusAsync(_tempDir);
        Assert.Equal("test-main", clean.Branch);
        Assert.Empty(clean.Changes);

        await File.WriteAllTextAsync(Path.Combine(_tempDir, "new file.txt"), "untracked\n");
        GitFileChangeDto untracked = Assert.Single((await _service.GetGitStatusAsync(_tempDir)).Changes);
        Assert.Equal("new file.txt", untracked.Path);
        Assert.Equal("A", untracked.Status);
        Assert.False(untracked.IsStaged);

        RunGit(_tempDir, "switch", "--detach");
        await File.AppendAllTextAsync(tracked, "second\n");
        GitStatusDto detached = await _service.GetGitStatusAsync(_tempDir);
        Assert.Equal("HEAD", detached.Branch);
        Assert.Equal(1, detached.Changes.Single(change => change.Path == "tracked.txt").Additions);
    }

    /// <summary>
    /// Releases the temporary files and resources owned by this test fixture.
    /// </summary>
    private static void RunGit(string cwd, params string[] args)
    {
        ProcessStartInfo psi = new()
        {
            FileName = "git",
            WorkingDirectory = cwd,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using Process p = Process.Start(psi)!;
        p.WaitForExit();
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {p.StandardError.ReadToEnd()}");
    }
    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { /* best effort */ }
    }
}
