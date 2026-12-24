using System.Diagnostics;
using System.Text;
using PocketPilot.Contracts;
using PocketPilot.Core;

namespace PocketPilot.Runtime;

/// <summary>Safe workspace file explorer and native Git CLI service for IDE clients.</summary>
public sealed class WorkspaceFileGitService(AppConfig config)
{
    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "bin", "obj", ".vs", ".idea", "dist", "out", "__pycache__",
    };

    public IReadOnlyList<FileEntryDto> ListDirectory(string cwd, string? relativePath = null)
    {
        string target = ResolveSafePath(cwd, relativePath);
        if (!Directory.Exists(target))
            throw new DirectoryNotFoundException($"Directory not found: {relativePath ?? "."}");

        string rootFull = Path.GetFullPath(cwd);
        List<FileEntryDto> entries = new();

        foreach (string dir in Directory.EnumerateDirectories(target)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
        {
            string name = Path.GetFileName(dir);
            if (IgnoredDirs.Contains(name)) continue;
            string rel = Path.GetRelativePath(rootFull, dir).Replace('\\', '/');
            entries.Add(new FileEntryDto(name, rel, IsDirectory: true, Size: null));
        }

        foreach (string file in Directory.EnumerateFiles(target)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
        {
            FileInfo info = new(file);
            string rel = Path.GetRelativePath(rootFull, file).Replace('\\', '/');
            entries.Add(new FileEntryDto(info.Name, rel, IsDirectory: false, info.Length));
        }

        return entries;
    }

    public FileContentDto ReadFile(string cwd, string relativePath)
    {
        string target = ResolveSafePath(cwd, relativePath);
        if (!File.Exists(target))
            throw new FileNotFoundException($"File not found: {relativePath}");

        FileInfo info = new(target);
        if (info.Length > 2 * 1024 * 1024)
            throw new InvalidOperationException("File is larger than 2 MB and cannot be opened in the editor.");

        string content = File.ReadAllText(target, Encoding.UTF8);
        return new FileContentDto(relativePath.Replace('\\', '/'), content);
    }

    public void WriteFile(string cwd, string relativePath, string content)
    {
        string target = ResolveSafePath(cwd, relativePath);
        string? parent = Path.GetDirectoryName(target);
        if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
        File.WriteAllText(target, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public async Task<GitStatusDto> GetGitStatusAsync(string cwd, CancellationToken ct = default)
    {
        string root = config.ResolveProjectPath(cwd);
        (int revCode, string revOut) = await RunGitAsync(root, new[] { "rev-parse", "--is-inside-work-tree" }, ct);
        if (revCode != 0 || !revOut.Trim().Equals("true", StringComparison.OrdinalIgnoreCase))
            return new GitStatusDto(false, null, 0, 0, []);

        (_, string branchOut) = await RunGitAsync(root, new[] { "rev-parse", "--abbrev-ref", "HEAD" }, ct);
        string? branch = string.IsNullOrWhiteSpace(branchOut) ? null : branchOut.Trim();

        (_, string porcelain) = await RunGitAsync(root, new[] { "status", "--porcelain=v1", "-uall" }, ct);
        (_, string numstat) = await RunGitAsync(root, new[] { "diff", "--numstat", "HEAD" }, ct);

        Dictionary<string, (int Add, int Del)> stats = new(StringComparer.OrdinalIgnoreCase);
        foreach (string line in numstat.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.TrimEnd('\r').Split('\t');
            if (parts.Length < 3) continue;
            int add = int.TryParse(parts[0], out int a) ? a : 0;
            int del = int.TryParse(parts[1], out int d) ? d : 0;
            stats[parts[2].Replace('\\', '/')] = (add, del);
        }

        List<GitFileChangeDto> changes = new();
        int totalAdd = 0;
        int totalDel = 0;

        foreach (string rawLine in porcelain.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.TrimEnd('\r');
            if (line.Length < 4) continue;
            string code = line[..2].Trim();
            string path = line[3..].Trim().Trim('"').Replace('\\', '/');
            if (path.Contains(" -> ", StringComparison.Ordinal))
                path = path[(path.IndexOf(" -> ", StringComparison.Ordinal) + 4)..];

            string status = code switch
            {
                "??" => "A",
                "A" or "AM" => "A",
                "D" => "D",
                "R" or "RM" => "R",
                _ => "M",
            };

            (int add, int del) = stats.TryGetValue(path, out (int Add, int Del) s) ? s : (0, 0);
            totalAdd += add;
            totalDel += del;
            changes.Add(new GitFileChangeDto(path, status, add, del));
        }

        return new GitStatusDto(true, branch, totalAdd, totalDel, changes);
    }

    public async Task<GitFileDiffDto> GetGitFileDiffAsync(string cwd, string relativePath, CancellationToken ct = default)
    {
        string root = config.ResolveProjectPath(cwd);
        string target = ResolveSafePath(root, relativePath);
        string normalizedRel = Path.GetRelativePath(root, target).Replace('\\', '/');

        (int headCode, string headContent) = await RunGitAsync(root, new[] { "show", $"HEAD:{normalizedRel}" }, ct);
        string original = headCode == 0 ? headContent : "";
        string modified = File.Exists(target) ? await File.ReadAllTextAsync(target, Encoding.UTF8, ct) : "";

        return new GitFileDiffDto(normalizedRel, original, modified);
    }

    private string ResolveSafePath(string cwd, string? relativePath)
    {
        string root = config.ResolveProjectPath(cwd);
        if (string.IsNullOrWhiteSpace(relativePath) || relativePath == ".")
            return root;

        string combined = Path.GetFullPath(Path.Combine(root, relativePath));
        StringComparison cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string trimmedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.Equals(combined, trimmedRoot, cmp) &&
            !combined.StartsWith(trimmedRoot + Path.DirectorySeparatorChar, cmp))
        {
            throw new InvalidOperationException("Requested path escapes workspace root.");
        }
        return combined;
    }

    private static async Task<(int ExitCode, string Stdout)> RunGitAsync(string cwd, string[] args, CancellationToken ct)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = cwd,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            foreach (string arg in args) psi.ArgumentList.Add(arg);

            using Process? p = Process.Start(psi);
            if (p is null) return (-1, "");
            string output = await p.StandardOutput.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            return (p.ExitCode, output);
        }
        catch
        {
            return (-1, "");
        }
    }
}
