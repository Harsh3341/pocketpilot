using System.Diagnostics;
using PocketPilot.Core;
using PocketPilot.Runtime;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class WorkspaceCheckpointTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "pp-checkpoint-" + Guid.NewGuid().ToString("N"));
    private readonly string _repoPath;
    private readonly AppConfig _config;

    public WorkspaceCheckpointTests()
    {
        _repoPath = Path.Combine(_tempDir, "repo");
        Directory.CreateDirectory(_repoPath);
        _config = new AppConfig { AllowedRoots = [_repoPath], DataDir = Path.Combine(_tempDir, ".data") };
        RunGit("init");
        RunGit("config", "user.email", "test@example.com");
        RunGit("config", "user.name", "Test User");
        File.WriteAllText(Path.Combine(_repoPath, "tracked.txt"), "version 1\n");
        RunGit("add", "tracked.txt");
        RunGit("commit", "-m", "initial");
    }

    [Fact]
    public async Task Checkpoint_PersistsAndRestoresOnlySelectedFilesWithoutChangingIndex()
    {
        using SqliteSessionStore store = new(_config.DataDir);
        WorkspaceCheckpointService service = new(_config, store);
        File.WriteAllText(Path.Combine(_repoPath, "tracked.txt"), "checkpoint version\n");
        RunGit("add", "tracked.txt");
        string stagedBlob = Assert.Single(RunGitOutput("rev-parse", ":tracked.txt"));
        File.WriteAllText(Path.Combine(_repoPath, "untracked.txt"), "untracked checkpoint\n");

        var checkpoint = await service.CreateAsync(_repoPath, "Before refactor");
        Assert.Equal(2, checkpoint.Files.Count);
        Assert.Contains("tracked.txt", checkpoint.Files);
        Assert.Contains("untracked.txt", checkpoint.Files);
        Assert.Contains(RunGitOutput("status", "--porcelain"), line => line.Contains("tracked.txt", StringComparison.Ordinal));
        Assert.Equal(stagedBlob, Assert.Single(RunGitOutput("rev-parse", ":tracked.txt")));

        File.WriteAllText(Path.Combine(_repoPath, "tracked.txt"), "later version\n");
        File.WriteAllText(Path.Combine(_repoPath, "untracked.txt"), "later untracked\n");
        File.WriteAllText(Path.Combine(_repoPath, "leave-alone.txt"), "preserve me\n");

        await service.RestoreFilesAsync(_repoPath, checkpoint.Id, ["tracked.txt", "untracked.txt"]);

        Assert.Equal("checkpoint version\n", NormalizeNewLines(File.ReadAllText(Path.Combine(_repoPath, "tracked.txt"))));
        Assert.Equal("untracked checkpoint\n", NormalizeNewLines(File.ReadAllText(Path.Combine(_repoPath, "untracked.txt"))));
        Assert.Equal("preserve me\n", NormalizeNewLines(File.ReadAllText(Path.Combine(_repoPath, "leave-alone.txt"))));
        Assert.Contains(RunGitOutput("status", "--porcelain"), line => line.Contains("tracked.txt", StringComparison.Ordinal));
        Assert.Equal(stagedBlob, Assert.Single(RunGitOutput("rev-parse", ":tracked.txt")));

        using SqliteSessionStore reopenedStore = new(_config.DataDir);
        WorkspaceCheckpointService reopenedService = new(_config, reopenedStore);
        var persisted = Assert.Single(await reopenedService.ListAsync(_repoPath));
        Assert.Equal(checkpoint.Id, persisted.Id);
        Assert.Equal(checkpoint.Files, persisted.Files);
    }

    [Fact]
    public async Task Restore_RejectsPathsOutsideRepository()
    {
        using SqliteSessionStore store = new(_config.DataDir);
        WorkspaceCheckpointService service = new(_config, store);
        var checkpoint = await service.CreateAsync(_repoPath, "Safe checkpoint");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RestoreFilesAsync(_repoPath, checkpoint.Id, ["../outside.txt"]));
    }

    private void RunGit(params string[] args) => _ = RunGitOutput(args);

    private static string NormalizeNewLines(string value) => value.Replace("\r\n", "\n", StringComparison.Ordinal);

    private string[] RunGitOutput(params string[] args)
    {
        ProcessStartInfo psi = new()
        {
            FileName = "git",
            WorkingDirectory = _repoPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in args) psi.ArgumentList.Add(arg);
        using Process process = Process.Start(psi)!;
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {error}");
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
