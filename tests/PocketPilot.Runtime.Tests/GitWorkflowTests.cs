using System.Diagnostics;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Represents the GitWorkflowTests type in PocketPilot.
/// It groups related behavior and data used by the application.
/// </summary>
public sealed class GitWorkflowTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppConfig _config;
    private readonly WorkspaceFileGitService _service;
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// Performs the StageUnstageAndCommit_UpdatesIsStagedAndCreatesCommit operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public async Task StageUnstageAndCommit_UpdatesIsStagedAndCreatesCommit()
    {
        RunGit(_tempDir, "init");
        RunGit(_tempDir, "config", "user.email", "test@example.com");
        RunGit(_tempDir, "config", "user.name", "Test User");

        string filePath = Path.Combine(_tempDir, "hello.txt");
        await File.WriteAllTextAsync(filePath, "v1\n");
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
    /// <summary>
    /// Performs the Dispose operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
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
