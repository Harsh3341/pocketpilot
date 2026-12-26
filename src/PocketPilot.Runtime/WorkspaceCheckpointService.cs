using System.Diagnostics;
using System.Text;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime.Persistence;

namespace PocketPilot.Runtime;

/// <summary>
/// Stores durable, named Git tree snapshots and restores selected workspace files.
/// </summary>
public sealed class WorkspaceCheckpointService(AppConfig config, SqliteSessionStore store)
{
    public async Task<WorkspaceCheckpointDto> CreateAsync(string repoPath, string label, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(label))
            throw new InvalidOperationException("Checkpoint name is required.");

        string workingPath = config.ResolveProjectPath(repoPath);
        (int rootCode, string rootOutput, string rootError) = await RunGitAsync(workingPath, ["rev-parse", "--show-toplevel"], null, ct);
        if (rootCode != 0)
            throw new InvalidOperationException($"Workspace checkpoints require a Git repository: {rootError.Trim()}");
        string root = Path.GetFullPath(rootOutput.Trim());

        (int branchCode, string branchOutput, _) = await RunGitAsync(root, ["symbolic-ref", "--short", "-q", "HEAD"], null, ct);
        string branch = branchCode == 0 && !string.IsNullOrWhiteSpace(branchOutput) ? branchOutput.Trim() : "(detached or unborn)";
        (int headCode, string headOutput, _) = await RunGitAsync(root, ["rev-parse", "--verify", "HEAD"], null, ct);

        string id = Guid.NewGuid().ToString("N");
        string checkpointRef = $"refs/pocketpilot/checkpoints/{id}";
        string tempIndex = Path.Combine(Path.GetTempPath(), $"pocketpilot-index-{id}");
        string treeSha;
        try
        {
            (int readCode, _, string readError) = headCode == 0
                ? await RunGitAsync(root, ["read-tree", headOutput.Trim()], tempIndex, ct)
                : await RunGitAsync(root, ["read-tree", "--empty"], tempIndex, ct);
            if (readCode != 0)
                throw new InvalidOperationException($"Could not prepare checkpoint index: {readError.Trim()}");

            (int addCode, _, string addError) = await RunGitAsync(root, ["add", "-A", "--", "."], tempIndex, ct);
            if (addCode != 0)
                throw new InvalidOperationException($"Could not capture workspace files: {addError.Trim()}");

            (int treeCode, string treeOutput, string treeError) = await RunGitAsync(root, ["write-tree"], tempIndex, ct);
            if (treeCode != 0)
                throw new InvalidOperationException($"Could not write checkpoint tree: {treeError.Trim()}");
            treeSha = treeOutput.Trim();
        }
        finally
        {
            TryDelete(tempIndex);
            TryDelete(tempIndex + ".lock");
        }

        (int refCode, _, string refError) = await RunGitAsync(root, ["update-ref", checkpointRef, treeSha], null, ct);
        if (refCode != 0)
            throw new InvalidOperationException($"Could not retain checkpoint data: {refError.Trim()}");

        DateTimeOffset createdAt = DateTimeOffset.UtcNow;
        try
        {
            store.InsertWorkspaceCheckpoint(id, root, label.Trim(), branch, treeSha, createdAt);
        }
        catch
        {
            await RunGitAsync(root, ["update-ref", "-d", checkpointRef], null, CancellationToken.None);
            throw;
        }

        IReadOnlyList<string> files = await ListTreeFilesAsync(root, treeSha, ct);
        return new WorkspaceCheckpointDto(id, root, label.Trim(), branch, createdAt, files);
    }

    public async Task<IReadOnlyList<WorkspaceCheckpointDto>> ListAsync(string repoPath, CancellationToken ct = default)
    {
        string workingPath = config.ResolveProjectPath(repoPath);
        (int rootCode, string rootOutput, string rootError) = await RunGitAsync(workingPath, ["rev-parse", "--show-toplevel"], null, ct);
        if (rootCode != 0)
            throw new InvalidOperationException($"Workspace checkpoints require a Git repository: {rootError.Trim()}");
        string root = Path.GetFullPath(rootOutput.Trim());

        List<WorkspaceCheckpointDto> checkpoints = [];
        foreach (var row in store.ListWorkspaceCheckpoints(root))
        {
            IReadOnlyList<string> files = await ListTreeFilesAsync(root, row.TreeSha, ct);
            checkpoints.Add(new WorkspaceCheckpointDto(row.Id, row.RepoPath, row.Label, row.Branch, row.CreatedAt, files));
        }
        return checkpoints;
    }

    public async Task RestoreFilesAsync(string repoPath, string checkpointId, IReadOnlyList<string> files, CancellationToken ct = default)
    {
        if (files.Count == 0)
            throw new InvalidOperationException("Select at least one file to restore.");
        if (files.Count > 500)
            throw new InvalidOperationException("A single restore can include at most 500 files.");

        (string workingRepo, string treeSha)? checkpoint = store.GetWorkspaceCheckpoint(checkpointId);
        if (checkpoint is null)
            throw new InvalidOperationException("Checkpoint was not found.");

        string workingPath = config.ResolveProjectPath(repoPath);
        (int rootCode, string rootOutput, string rootError) = await RunGitAsync(workingPath, ["rev-parse", "--show-toplevel"], null, ct);
        if (rootCode != 0)
            throw new InvalidOperationException($"Workspace checkpoints require a Git repository: {rootError.Trim()}");
        string root = Path.GetFullPath(rootOutput.Trim());
        if (!string.Equals(root, checkpoint.Value.workingRepo, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidOperationException("Checkpoint belongs to a different repository.");

        StringComparer pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        HashSet<string> snapshotFiles = (await ListTreeFilesAsync(root, checkpoint.Value.treeSha, ct))
            .ToHashSet(pathComparer);
        HashSet<string> selected = new(pathComparer);
        foreach (string suppliedPath in files)
        {
            if (string.IsNullOrWhiteSpace(suppliedPath) || Path.IsPathRooted(suppliedPath))
                throw new InvalidOperationException("Checkpoint file paths must be relative to the repository.");
            string normalized = suppliedPath.Replace('\\', '/');
            string target = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
            string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!target.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new InvalidOperationException("Checkpoint file path escapes the repository root.");
            if (!snapshotFiles.TryGetValue(normalized, out string? path))
                throw new InvalidOperationException($"File is not present in this checkpoint: {normalized}");
            selected.Add(path);
        }

        // NUL framing keeps filenames literal and avoids command-line length limits.
        (int restoreCode, _, string restoreError) = await RunGitAsync(root,
            ["--literal-pathspecs", "restore", $"--source={checkpoint.Value.treeSha}", "--worktree",
             "--pathspec-from-file=-", "--pathspec-file-nul"], null, ct, string.Join('\0', selected) + '\0');
        if (restoreCode != 0)
            throw new InvalidOperationException($"Could not restore selected files: {restoreError.Trim()}");
    }

    private static async Task<IReadOnlyList<string>> ListTreeFilesAsync(string repoPath, string treeSha, CancellationToken ct)
    {
        (int code, string output, string error) = await RunGitAsync(repoPath, ["ls-tree", "-r", "-z", "--name-only", treeSha], null, ct);
        if (code != 0)
            throw new InvalidOperationException($"Could not read checkpoint files: {error.Trim()}");
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Select(path => path.Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunGitAsync(
        string cwd, string[] args, string? indexPath, CancellationToken ct, string? input = null)
    {
        try
        {
            ProcessStartInfo psi = new()
            {
                FileName = "git",
                WorkingDirectory = cwd,
                RedirectStandardOutput = true,
                RedirectStandardInput = input is not null,
                StandardInputEncoding = input is null ? null : new UTF8Encoding(false),
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            if (indexPath is not null) psi.Environment["GIT_INDEX_FILE"] = indexPath;
            foreach (string arg in args) psi.ArgumentList.Add(arg);

            using Process? process = Process.Start(psi);
            if (process is null) return (-1, "", "Failed to start git.");
            Task<string> stdout = process.StandardOutput.ReadToEndAsync(ct);
            Task<string> stderr = process.StandardError.ReadToEndAsync(ct);
            if (input is not null)
            {
                using StreamWriter stdin = process.StandardInput;
                await stdin.WriteAsync(input.AsMemory(), ct);
            }
            await process.WaitForExitAsync(ct);
            return (process.ExitCode, await stdout, await stderr);
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
