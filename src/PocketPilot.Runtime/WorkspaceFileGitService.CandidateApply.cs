using System.Security.Cryptography;
using System.Text;
using PocketPilot.Contracts;

namespace PocketPilot.Runtime;

public sealed partial class WorkspaceFileGitService
{
    private sealed record CandidateFile(string Relative, string Target, byte[]? Before, byte[]? After, UnixFileMode? Mode);

    /// <summary>Copies an approved candidate into a clean destination pinned to the original commit.</summary>
    public async Task ApplyApprovedMissionCandidateAsync(string sourceDirectory, string destinationDirectory,
        string baseCommit, string expectedFingerprint, IReadOnlyList<MissionAttemptFileDto> files, CancellationToken ct)
    {
        string source = config.ResolveProjectPath(sourceDirectory);
        string destination = config.ResolveProjectPath(destinationDirectory);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) || files.Count == 0)
            throw new InvalidOperationException("A separate candidate with changed files is required.");
        RejectLinksWithinAllowedRoot(source);
        RejectLinksWithinAllowedRoot(destination);

        async Task CheckDestination()
        {
            var (code, status, error) = await RunGitWithErrorAsync(destination,
                ["status", "--porcelain=v1", "-z", "--untracked-files=all", "--", ".", ":!.pocketpilot-worktrees"], ct);
            var (headCode, head) = await RunGitAsync(destination, ["rev-parse", "--verify", "HEAD"], ct);
            if (code != 0 || headCode != 0 || head.Trim() != baseCommit || status.Length != 0)
                throw new InvalidOperationException("Destination must be clean and still at the mission baseline. No files were applied. " + error.Trim());
        }

        async Task CheckCandidate()
        {
            var (commit, fingerprint) = await GetCandidateFingerprintAsync(source, ct);
            if (commit != baseCommit || fingerprint != expectedFingerprint)
                throw new InvalidOperationException("Candidate changed or its HEAD moved. Review it again before applying.");
        }

        await CheckDestination();
        await CheckCandidate();
        var (diffCode, diff) = await RunGitAsync(source, ["diff", "--name-status", "-z", "--no-renames", "HEAD", "--"], ct);
        var (otherCode, others) = await RunGitAsync(source, ["ls-files", "--others", "--exclude-standard", "-z"], ct);
        var (summaryCode, summary) = await RunGitAsync(source, ["diff", "--summary", "HEAD", "--"], ct);
        if (diffCode != 0 || otherCode != 0 || summaryCode != 0 || summary.Contains("mode change", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Candidate changes could not be safely enumerated or include mode changes.");
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        Dictionary<string, string> actual = new(comparer);
        string[] parts = diff.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length % 2 != 0) throw new InvalidOperationException("Invalid candidate diff.");
        for (int index = 0; index < parts.Length; index += 2)
        {
            if (parts[index] is not ("A" or "M" or "D")) throw new InvalidOperationException("Unsupported candidate change.");
            actual.Add(parts[index + 1], parts[index]);
        }
        foreach (string path in others.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            if (!actual.TryAdd(path, "A")) throw new InvalidOperationException("Duplicate candidate path.");
        if (actual.Count != files.Count || files.Any(file => !actual.TryGetValue(file.Path, out string? status) || status != file.Status))
            throw new InvalidOperationException("Candidate file list changed. Rebuild and review the candidate.");

        List<CandidateFile> prepared = [];
        long totalBytes = 0;
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            string relative = file.Path;
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) ||
                relative.Contains('\\') || relative.Split('/').Any(s => s is "" or "." or ".." || s.Equals(".git", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Unsafe candidate path.");
            string sourcePath = ResolveSafePath(source, relative);
            string target = ResolveSafePath(destination, relative);
            RejectLinksWithinAllowedRoot(Path.Combine(source, relative));
            RejectLinksWithinAllowedRoot(Path.Combine(destination, relative));
            if (Directory.Exists(target) || Directory.Exists(sourcePath)) throw new InvalidOperationException("Directory changes require manual integration.");
            byte[]? before = File.Exists(target) ? await ReadBounded(target, ct) : null;
            byte[]? after = file.Status == "D" ? null : File.Exists(sourcePath) ? await ReadBounded(sourcePath, ct)
                : throw new InvalidOperationException($"Candidate file '{relative}' is missing.");
            if ((file.Status == "A") != (before is null))
                throw new InvalidOperationException($"Destination path '{relative}' differs from the baseline.");
            if (before is not null)
            {
                // Verify the actual working file against the committed blob, including files hidden by index flags.
                var (treeCode, tree) = await RunGitAsync(destination, ["ls-tree", "-z", "HEAD", "--", relative], ct);
                string[] header = tree.Split('\t')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (treeCode != 0 || header.Length != 3 || header[1] != "blob" || header[0] is not ("100644" or "100755") ||
                    !GitBlobHash(before, header[2].Length).Equals(header[2], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Destination file '{relative}' does not exactly match the committed baseline. Line-ending conversions and links require manual integration.");
            }
            totalBytes += (before?.Length ?? 0) + (after?.Length ?? 0);
            if (totalBytes > 256L * 1024 * 1024) throw new InvalidOperationException("Candidate exceeds the local apply size limit.");
            UnixFileMode? mode = !OperatingSystem.IsWindows() && after is not null ? File.GetUnixFileMode(sourcePath) : null;
            prepared.Add(new(relative, target, before, after, mode));
        }

        await CheckCandidate();
        await CheckDestination();
        ct.ThrowIfCancellationRequested();
        List<CandidateFile> written = [];
        try
        {
            foreach (var file in prepared)
            {
                ct.ThrowIfCancellationRequested();
                RejectLinksWithinAllowedRoot(Path.Combine(destination, file.Relative));
                if (!await Matches(file.Target, file.Before, ct))
                    throw new InvalidOperationException($"Destination changed during application: '{file.Relative}'.");
                // Track before writing so a partial write is also considered for recovery.
                written.Add(file);
                await Write(file.Target, file.After, file.Mode, ct);
            }
        }
        catch (Exception ex)
        {
            List<string> unresolved = [];
            foreach (var file in written.AsEnumerable().Reverse())
            {
                try
                {
                    RejectLinksWithinAllowedRoot(Path.Combine(destination, file.Relative));
                    if (await Matches(file.Target, file.Before, CancellationToken.None)) continue;
                    if (!await Matches(file.Target, file.After, CancellationToken.None)) { unresolved.Add(file.Relative); continue; }
                    await Write(file.Target, file.Before, null, CancellationToken.None);
                }
                catch { unresolved.Add(file.Relative); }
            }
            throw new InvalidOperationException(unresolved.Count == 0
                ? "Application failed; written files were restored. " + ex.Message
                : "Application failed. Inspect these paths before continuing: " + string.Join(", ", unresolved), ex);
        }
    }

    private static async Task<byte[]> ReadBounded(string path, CancellationToken ct)
    {
        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > 64L * 1024 * 1024) throw new InvalidOperationException("A candidate file exceeds 64 MiB.");
        byte[] content = new byte[checked((int)stream.Length)];
        await stream.ReadExactlyAsync(content, ct);
        if (stream.Length != content.Length || stream.ReadByte() != -1)
            throw new IOException("A file changed while it was being inspected.");
        return content;
    }

    private static string GitBlobHash(byte[] content, int hashLength)
    {
        byte[] header = Encoding.ASCII.GetBytes($"blob {content.Length}\0");
        using var hash = IncrementalHash.CreateHash(hashLength == 64 ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1);
        hash.AppendData(header);
        hash.AppendData(content);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static async Task<bool> Matches(string path, byte[]? expected, CancellationToken ct)
    {
        if (expected is null) return !File.Exists(path) && !Directory.Exists(path);
        if (!File.Exists(path)) return false;
        try { return (await ReadBounded(path, ct)).AsSpan().SequenceEqual(expected); }
        catch (IOException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static async Task Write(string path, byte[]? bytes, UnixFileMode? mode, CancellationToken ct)
    {
        if (bytes is null) { File.Delete(path); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes, ct);
        if (!OperatingSystem.IsWindows() && mode.HasValue) File.SetUnixFileMode(path, mode.Value);
    }

    private void RejectLinksWithinAllowedRoot(string path)
    {
        string full = Path.GetFullPath(path);
        foreach (string allowedRoot in config.AllowedRoots)
        {
            string root = Path.GetFullPath(allowedRoot);
            if (!IsSameOrDescendant(full, root)) continue;
            string relative = Path.GetRelativePath(root, full);
            string current = ResolvePhysicalPath(root);
            if (relative == ".") return;
            foreach (string segment in relative.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                try
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new InvalidOperationException("Symbolic links and junctions require manual integration.");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
            return;
        }
        throw new InvalidOperationException("Candidate path is outside configured workspace roots.");
    }
}
