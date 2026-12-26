using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Core;

namespace PocketPilot.Runtime;

/// <summary>
/// Provides workspace file access and native Git operations to IDE clients.
/// File paths are constrained to configured roots after symbolic-link resolution.
/// Git commands run with argument lists rather than shell interpolation.
/// </summary>
public sealed partial class WorkspaceFileGitService(AppConfig config)
{
    private static readonly HashSet<string> IgnoredDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "node_modules", "bin", "obj", ".vs", ".idea", "dist", "out", "__pycache__", ".pocketpilot-worktrees",
    };
    /// <summary>
    /// Lists visible files and directories beneath a workspace path.
    /// Ignored build and dependency directories are omitted from the listing.
    /// </summary>
    public IReadOnlyList<FileEntryDto> ListDirectory(string cwd, string? relativePath = null)
    {
        string target = ResolveSafePath(cwd, relativePath);
        if (!Directory.Exists(target))
            throw new DirectoryNotFoundException($"Directory not found: {relativePath ?? "."}");

        string rootFull = ResolvePhysicalPath(config.ResolveProjectPath(cwd));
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
    /// <summary>
    /// Reads a UTF-8 file beneath the selected workspace after resolving symbolic links.
    /// Files larger than 2 MB are rejected to bound editor memory and IPC payload size.
    /// The returned path is the caller's normalized relative path.
    /// </summary>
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
    /// <summary>
    /// Writes UTF-8 text beneath the selected workspace after resolving symbolic links.
    /// Creates missing parent directories and omits a byte-order mark.
    /// </summary>
    public void WriteFile(string cwd, string relativePath, string content)
    {
        string target = ResolveSafePath(cwd, relativePath);
        string? parent = Path.GetDirectoryName(target);
        if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
        File.WriteAllText(target, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
    /// <summary>
    /// Reads branch, staged and unstaged changes, and tracked-file line counts from Git.
    /// </summary>
    public async Task<GitStatusDto> GetGitStatusAsync(string cwd, CancellationToken ct = default)
    {
        string root = config.ResolveProjectPath(cwd);
        (int statusCode, string porcelain) = await RunGitAsync(
            root, ["status", "--porcelain=v1", "--branch", "--no-ahead-behind", "-uall"], ct);
        if (statusCode != 0 || !porcelain.StartsWith("## ", StringComparison.Ordinal))
            return new GitStatusDto(false, null, 0, 0, []);

        string[] lines = porcelain.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        string branch = ParseStatusBranch(lines[0].TrimEnd('\r'));
        IEnumerable<string> fileLines = lines.Skip(1);

        // Untracked files have no HEAD diff. Skip the second Git process when there are no tracked changes.
        string numstat = "";
        if (fileLines.Any(line => !line.StartsWith("?? ", StringComparison.Ordinal)))
            (_, numstat) = await RunGitAsync(root, ["diff", "--numstat", "HEAD"], ct);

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

        foreach (string rawLine in fileLines)
        {
            string line = rawLine.TrimEnd('\r');
            if (line.Length < 4) continue;
            string code = line[..2].Trim();
            bool isStaged = line[0] != ' ' && line[0] != '?';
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
            changes.Add(new GitFileChangeDto(path, status, add, del, isStaged));
        }

        return new GitStatusDto(true, branch, totalAdd, totalDel, changes);
    }

    private static string ParseStatusBranch(string header)
    {
        string branch = header[3..];
        if (branch.Equals("HEAD (no branch)", StringComparison.Ordinal) ||
            branch.StartsWith("No commits yet on ", StringComparison.Ordinal) ||
            branch.StartsWith("Initial commit on ", StringComparison.Ordinal))
            return "HEAD";

        int upstream = branch.IndexOf("...", StringComparison.Ordinal);
        return upstream >= 0 ? branch[..upstream] : branch;
    }
    /// <summary>
    /// Returns the diff for one workspace-relative file between the requested Git refs.
    /// </summary>
    public async Task<GitFileDiffDto> GetGitFileDiffAsync(
        string cwd,
        string relativePath,
        string? baseRef = null,
        string? targetRef = null,
        CancellationToken ct = default)
    {
        string lexicalRoot = config.ResolveProjectPath(cwd);
        string root = ResolvePhysicalPath(lexicalRoot);
        string target = ResolveSafePath(lexicalRoot, relativePath);
        string normalizedRel = Path.GetRelativePath(root, target).Replace('\\', '/');

        string resolvedBase = string.IsNullOrWhiteSpace(baseRef) ? "HEAD" : baseRef.Trim();
        (int baseCode, string baseContent) = await RunGitAsync(root, new[] { "show", $"{resolvedBase}:{normalizedRel}" }, ct);
        string original = baseCode == 0 ? baseContent : "";

        string modified;
        if (!string.IsNullOrWhiteSpace(targetRef))
        {
            (int targetCode, string targetContent) = await RunGitAsync(root, new[] { "show", $"{targetRef.Trim()}:{normalizedRel}" }, ct);
            modified = targetCode == 0 ? targetContent : "";
        }
        else
        {
            modified = File.Exists(target) ? await File.ReadAllTextAsync(target, Encoding.UTF8, ct) : "";
        }

        return new GitFileDiffDto(normalizedRel, original, modified, resolvedBase, targetRef);
    }
    /// <summary>
    /// Lists recent commits reachable from the workspace's current branch.
    /// </summary>
    public async Task<IReadOnlyList<GitCommitSummaryDto>> ListRecentCommitsAsync(
        string cwd,
        int limit = 25,
        CancellationToken ct = default)
    {
        string root = config.ResolveProjectPath(cwd);
        int clamped = Math.Clamp(limit, 1, 100);
        (int code, string output) = await RunGitAsync(
            root,
            new[] { "log", $"-n{clamped}", "--format=%H%x1f%h%x1f%s%x1f%an%x1f%aI" },
            ct);
        if (code != 0 || string.IsNullOrWhiteSpace(output))
            return [];

        List<GitCommitSummaryDto> commits = new();
        foreach (string rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = rawLine.TrimEnd('\r').Split('\x1f');
            if (parts.Length < 5) continue;
            DateTimeOffset date = DateTimeOffset.TryParse(parts[4], out DateTimeOffset parsed)
                ? parsed
                : DateTimeOffset.UtcNow;
            commits.Add(new GitCommitSummaryDto(parts[0], parts[1], parts[2], parts[3], date));
        }
        return commits;
    }
    /// <summary>
    /// Lists files changed by the selected commit and computes their line-change totals.
    /// </summary>
    public async Task<GitStatusDto> GetGitCommitChangesAsync(string cwd, string commitSha, CancellationToken ct = default)
    {
        string root = config.ResolveProjectPath(cwd);
        string sha = commitSha.Trim();
        (_, string numstat) = await RunGitAsync(root, new[] { "diff-tree", "--no-commit-id", "--numstat", "-r", "--root", sha }, ct);
        (_, string nameStatus) = await RunGitAsync(root, new[] { "diff-tree", "--no-commit-id", "--name-status", "-r", "--root", sha }, ct);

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
        foreach (string line in nameStatus.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.TrimEnd('\r').Split('\t');
            if (parts.Length < 2) continue;
            string status = parts[0].Length > 0 ? parts[0][..1] : "M";
            string path = parts[^1].Replace('\\', '/');
            (int add, int del) = stats.TryGetValue(path, out (int Add, int Del) s) ? s : (0, 0);
            totalAdd += add;
            totalDel += del;
            changes.Add(new GitFileChangeDto(path, status, add, del));
        }

        return new GitStatusDto(true, sha[..Math.Min(7, sha.Length)], totalAdd, totalDel, changes);
    }
    /// <summary>
    /// Stages selected workspace-relative paths, or all changes when no paths are supplied.
    /// </summary>
    public async Task<GitStatusDto> StageFilesAsync(string cwd, IReadOnlyList<string>? paths = null, CancellationToken ct = default)
    {
        string lexicalRoot = config.ResolveProjectPath(cwd);
        string root = ResolvePhysicalPath(lexicalRoot);
        List<string> args = ["add"];
        if (paths is null || paths.Count == 0)
        {
            args.Add("-A");
        }
        else
        {
            args.Add("--");
            foreach (string p in paths)
            {
                string safe = ResolveSafePath(lexicalRoot, p);
                args.Add(Path.GetRelativePath(root, safe).Replace('\\', '/'));
            }
        }

        (int code, _, string stderr) = await RunGitWithErrorAsync(root, args.ToArray(), ct);
        if (code != 0)
            throw new InvalidOperationException($"git add failed: {stderr.Trim()}");

        return await GetGitStatusAsync(lexicalRoot, ct);
    }
    /// <summary>
    /// Removes selected paths from the Git index without modifying working-tree files.
    /// </summary>
    public async Task<GitStatusDto> UnstageFilesAsync(string cwd, IReadOnlyList<string>? paths = null, CancellationToken ct = default)
    {
        string lexicalRoot = config.ResolveProjectPath(cwd);
        string root = ResolvePhysicalPath(lexicalRoot);
        List<string> args = ["reset", "HEAD"];
        List<string> normalizedPaths = [];
        if (paths is { Count: > 0 })
        {
            args.Add("--");
            foreach (string p in paths)
            {
                string safe = ResolveSafePath(lexicalRoot, p);
                string rel = Path.GetRelativePath(root, safe).Replace('\\', '/');
                normalizedPaths.Add(rel);
                args.Add(rel);
            }
        }

        (int code, _, string stderr) = await RunGitWithErrorAsync(root, args.ToArray(), ct);
        if (code != 0 && normalizedPaths.Count > 0)
        {
            // Fallback for repos with no initial commit (unborn HEAD)
            List<string> rmArgs = ["rm", "--cached", "--"];
            rmArgs.AddRange(normalizedPaths);
            (int rmCode, _, string rmErr) = await RunGitWithErrorAsync(root, rmArgs.ToArray(), ct);
            if (rmCode != 0)
                throw new InvalidOperationException($"git unstage failed: {(string.IsNullOrWhiteSpace(rmErr) ? stderr : rmErr).Trim()}");
        }
        else if (code != 0)
        {
            throw new InvalidOperationException($"git reset failed: {stderr.Trim()}");
        }

        return await GetGitStatusAsync(lexicalRoot, ct);
    }
    /// <summary>
    /// Commits staged changes, optionally staging all eligible workspace changes first.
    /// </summary>
    public async Task<GitCommitResultDto> CommitAsync(
        string cwd,
        string message,
        bool stageAll = false,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(message))
            return new GitCommitResultDto(false, null, "Commit message is required.");

        string root = config.ResolveProjectPath(cwd);
        if (stageAll)
        {
            (int addCode, _, string addErr) = await RunGitWithErrorAsync(root, ["add", "-A"], ct);
            if (addCode != 0)
                return new GitCommitResultDto(false, null, $"git add failed: {addErr.Trim()}");
        }

        (int code, string stdout, string stderr) = await RunGitWithErrorAsync(root, ["commit", "-m", message.Trim()], ct);
        if (code != 0)
        {
            string err = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            return new GitCommitResultDto(false, null, err.Trim());
        }

        (_, string shaOut) = await RunGitAsync(root, ["rev-parse", "--short", "HEAD"], ct);
        string sha = shaOut.Trim();
        return new GitCommitResultDto(true, string.IsNullOrWhiteSpace(sha) ? null : sha, $"Committed {sha}".Trim());
    }
    /// <summary>
    /// Pushes the current branch and optionally sets its upstream tracking branch.
    /// </summary>
    public async Task<GitPushResultDto> PushAsync(string cwd, bool setUpstream = true, CancellationToken ct = default)
    {
        string root = config.ResolveProjectPath(cwd);
        (int code, string stdout, string stderr) = await RunGitWithErrorAsync(root, ["push"], ct);
        if (code != 0 && setUpstream && stderr.Contains("has no upstream branch", StringComparison.OrdinalIgnoreCase))
        {
            (code, stdout, stderr) = await RunGitWithErrorAsync(root, ["push", "-u", "origin", "HEAD"], ct);
        }

        if (code != 0)
        {
            string err = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            return new GitPushResultDto(false, err.Trim());
        }

        string msg = string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : stderr.Trim();
        return new GitPushResultDto(true, string.IsNullOrWhiteSpace(msg) ? "Pushed successfully." : msg);
    }
    /// <summary>
    /// Reads pull request status for the current repository branch through GitHub CLI.
    /// </summary>
    public async Task<PullRequestInfoDto> GetPullRequestStatusAsync(string cwd, CancellationToken ct = default)
    {
        string root = config.ResolveProjectPath(cwd);
        (int code, string stdout, string stderr) = await RunProcessWithErrorAsync(
            "gh",
            root,
            ["pr", "view", "--json", "number,title,url,state,statusCheckRollup"],
            ct);

        if (code != 0)
        {
            string err = (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim();
            bool notFound = err.Contains("no pull requests found", StringComparison.OrdinalIgnoreCase);
            return new PullRequestInfoDto(false, null, null, null, null, [], notFound ? null : err);
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(stdout);
            JsonElement rootEl = doc.RootElement;
            int? number = rootEl.TryGetProperty("number", out JsonElement n) && n.TryGetInt32(out int num) ? num : null;
            string? title = rootEl.TryGetProperty("title", out JsonElement t) ? t.GetString() : null;
            string? url = rootEl.TryGetProperty("url", out JsonElement u) ? u.GetString() : null;
            string? state = rootEl.TryGetProperty("state", out JsonElement st) ? st.GetString() : null;

            List<PullRequestCheckDto> checks = [];
            if (rootEl.TryGetProperty("statusCheckRollup", out JsonElement rollup) && rollup.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in rollup.EnumerateArray())
                {
                    string name = item.TryGetProperty("name", out JsonElement nm) ? nm.GetString() ?? "check"
                        : item.TryGetProperty("context", out JsonElement cx) ? cx.GetString() ?? "check"
                        : "check";
                    string status = item.TryGetProperty("status", out JsonElement s) ? s.GetString() ?? ""
                        : item.TryGetProperty("state", out JsonElement s2) ? s2.GetString() ?? ""
                        : "";
                    string? conclusion = item.TryGetProperty("conclusion", out JsonElement c) ? c.GetString() : null;
                    string? detailsUrl = item.TryGetProperty("detailsUrl", out JsonElement d) ? d.GetString()
                        : item.TryGetProperty("targetUrl", out JsonElement d2) ? d2.GetString()
                        : null;
                    checks.Add(new PullRequestCheckDto(name, status, conclusion, detailsUrl));
                }
            }

            return new PullRequestInfoDto(true, number, title, url, state, checks);
        }
        catch (Exception ex)
        {
            return new PullRequestInfoDto(false, null, null, null, null, [], $"Failed to parse gh pr view output: {ex.Message}");
        }
    }
    /// <summary>
    /// Reads submitted reviews and inline review comments for the current pull request.
    /// </summary>
    /// <summary>
    /// Reads review summaries and inline comments for the current pull request.
    /// </summary>
    public async Task<PullRequestFeedbackDto> GetPullRequestFeedbackAsync(string cwd, CancellationToken ct = default)
    {
        string root = config.ResolveProjectPath(cwd);
        PullRequestInfoDto pullRequest = await GetPullRequestStatusAsync(root, ct);
        if (!pullRequest.Exists)
            return new PullRequestFeedbackDto(false, null, null, [], pullRequest.Error);
        if (pullRequest.Number is not int number)
            return new PullRequestFeedbackDto(true, null, pullRequest.Url, [], "The pull request number is unavailable.");

        (int repoCode, string repoOutput, string repoError) = await RunProcessWithErrorAsync(
            "gh", root, ["repo", "view", "--json", "nameWithOwner"], ct);
        if (repoCode != 0)
            return new PullRequestFeedbackDto(true, number, pullRequest.Url, [], NormalizeProcessError(repoOutput, repoError));

        string? repository;
        try
        {
            using JsonDocument repoDoc = JsonDocument.Parse(repoOutput);
            repository = repoDoc.RootElement.TryGetProperty("nameWithOwner", out JsonElement name) ? name.GetString() : null;
        }
        catch (JsonException ex)
        {
            return new PullRequestFeedbackDto(true, number, pullRequest.Url, [], $"Failed to parse repository details: {ex.Message}");
        }
        if (string.IsNullOrWhiteSpace(repository) || repository.Contains(' '))
            return new PullRequestFeedbackDto(true, number, pullRequest.Url, [], "GitHub CLI did not return a valid repository name.");

        List<PullRequestFeedbackItemDto> feedback = [];
        (int reviewCode, string reviewOutput, string reviewError) = await RunProcessWithErrorAsync(
            "gh", root, ["pr", "view", number.ToString(System.Globalization.CultureInfo.InvariantCulture), "--json", "reviews"], ct);
        if (reviewCode == 0)
        {
            try
            {
                using JsonDocument reviewsDoc = JsonDocument.Parse(reviewOutput);
                if (reviewsDoc.RootElement.TryGetProperty("reviews", out JsonElement reviews) && reviews.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement review in reviews.EnumerateArray())
                    {
                        string body = JsonString(review, "body").Trim();
                        if (body.Length == 0) continue;
                        string state = JsonString(review, "state");
                        string author = review.TryGetProperty("author", out JsonElement authorElement)
                            ? JsonString(authorElement, "login")
                            : "reviewer";
                        string id = JsonString(review, "id");
                        feedback.Add(new PullRequestFeedbackItemDto(
                            string.IsNullOrWhiteSpace(id) ? Guid.NewGuid().ToString("N") : id,
                            string.IsNullOrWhiteSpace(state) ? "PR review" : $"PR review · {state}",
                            string.IsNullOrWhiteSpace(author) ? "reviewer" : author,
                            body));
                    }
                }
            }
            catch (JsonException ex)
            {
                Log.Debug($"Could not parse pull request review summaries: {ex.Message}");
            }
        }
        else
        {
            Log.Debug($"Could not read pull request review summaries: {NormalizeProcessError(reviewOutput, reviewError)}");
        }

        string route = $"repos/{repository}/pulls/{number.ToString(System.Globalization.CultureInfo.InvariantCulture)}/comments?per_page=100";
        (int commentsCode, string commentsOutput, string commentsError) = await RunProcessWithErrorAsync(
            "gh", root, ["api", route], ct);
        if (commentsCode != 0)
            return new PullRequestFeedbackDto(true, number, pullRequest.Url, feedback,
                NormalizeProcessError(commentsOutput, commentsError));

        try
        {
            using JsonDocument commentsDoc = JsonDocument.Parse(commentsOutput);
            if (commentsDoc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement comment in commentsDoc.RootElement.EnumerateArray())
                {
                    string body = JsonString(comment, "body").Trim();
                    if (body.Length == 0) continue;
                    string author = comment.TryGetProperty("user", out JsonElement user)
                        ? JsonString(user, "login")
                        : "reviewer";
                    string? path = JsonString(comment, "path");
                    int? line = comment.TryGetProperty("line", out JsonElement lineEl) && lineEl.TryGetInt32(out int currentLine)
                        ? currentLine
                        : comment.TryGetProperty("original_line", out JsonElement originalLineEl) && originalLineEl.TryGetInt32(out int oldLine)
                            ? oldLine
                            : null;
                    string id = comment.TryGetProperty("id", out JsonElement idElement) ? idElement.ToString() : Guid.NewGuid().ToString("N");
                    feedback.Add(new PullRequestFeedbackItemDto(
                        id,
                        "Inline review",
                        string.IsNullOrWhiteSpace(author) ? "reviewer" : author,
                        body,
                        string.IsNullOrWhiteSpace(path) ? null : path,
                        line,
                        JsonString(comment, "html_url")));
                }
            }
            return new PullRequestFeedbackDto(true, number, pullRequest.Url, feedback);
        }
        catch (JsonException ex)
        {
            return new PullRequestFeedbackDto(true, number, pullRequest.Url, feedback, $"Failed to parse pull request comments: {ex.Message}");
        }
    }

    private static string JsonString(JsonElement value, string property)
        => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out JsonElement child) && child.ValueKind == JsonValueKind.String
            ? child.GetString() ?? ""
            : "";

    private static string NormalizeProcessError(string stdout, string stderr)
        => (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim();
    /// <summary>
    /// Creates a pull request from the supplied workspace, title, body, and draft settings.
    /// </summary>
    public async Task<PullRequestInfoDto> CreatePullRequestAsync(CreatePrRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
            return new PullRequestInfoDto(false, null, null, null, null, [], "PR title is required.");

        string root = config.ResolveProjectPath(request.Cwd);
        List<string> args = ["pr", "create", "--title", request.Title.Trim(), "--body", (request.Body ?? "").Trim()];
        if (!string.IsNullOrWhiteSpace(request.BaseBranch))
        {
            args.Add("--base");
            args.Add(request.BaseBranch.Trim());
        }
        if (request.Draft)
            args.Add("--draft");

        (int code, string stdout, string stderr) = await RunProcessWithErrorAsync("gh", root, args.ToArray(), ct);
        if (code != 0)
        {
            string err = (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim();
            return new PullRequestInfoDto(false, null, null, null, null, [], err);
        }

        PullRequestInfoDto info = await GetPullRequestStatusAsync(root, ct);
        if (info.Exists) return info;

        string? createdUrl = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .LastOrDefault(l => l.StartsWith("http", StringComparison.OrdinalIgnoreCase));
        return new PullRequestInfoDto(true, null, request.Title.Trim(), createdUrl, "OPEN", []);
    }
    /// <summary>
    /// Builds a bounded unified diff summary for review or agent prompting.
    /// </summary>
    public async Task<string> GetUnifiedDiffSummaryAsync(string cwd, int maxChars = 24000, CancellationToken ct = default)
    {
        string root = config.ResolveProjectPath(cwd);
        (int code, string status) = await RunGitAsync(root, new[] { "status", "--short" }, ct);
        if (code != 0) return "";

        (_, string diff) = await RunGitAsync(root, new[] { "diff", "HEAD" }, ct);
        if (string.IsNullOrWhiteSpace(diff))
            (_, diff) = await RunGitAsync(root, new[] { "diff" }, ct);

        StringBuilder sb = new();
        if (!string.IsNullOrWhiteSpace(status))
        {
            sb.AppendLine("### git status --short");
            sb.AppendLine(status.TrimEnd());
            sb.AppendLine();
        }
        if (!string.IsNullOrWhiteSpace(diff))
        {
            sb.AppendLine("### git diff");
            sb.AppendLine(diff.Length > maxChars ? diff[..maxChars] + "\n... [diff truncated]" : diff);
        }
        return sb.ToString();
    }

    /// <summary>Captures the current commit and changed-path list without modifying the workspace.</summary>
    public async Task<MissionBaselineDto> CaptureMissionBaselineAsync(string cwd, CancellationToken ct = default)
    {
        string root = config.ResolveProjectPath(cwd);
        GitStatusDto status = await GetGitStatusAsync(root, ct);
        if (!status.IsGitRepo) return new MissionBaselineDto(null, []);

        (int code, string output) = await RunGitAsync(root, ["rev-parse", "--verify", "HEAD"], ct);
        string? commit = code == 0 && !string.IsNullOrWhiteSpace(output) ? output.Trim() : null;
        return new MissionBaselineDto(commit, status.Changes.ToArray());
    }

    /// <summary>Captures content fingerprints for changed paths before a mission attempt runs.</summary>
    public async Task<MissionFileSnapshot> CaptureMissionFileSnapshotAsync(string cwd, CancellationToken ct = default)
    {
        string root = config.ResolveProjectPath(cwd);
        GitStatusDto status = await GetGitStatusAsync(root, ct);
        Dictionary<string, MissionFileSnapshotEntry> snapshot = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (!status.IsGitRepo) return new MissionFileSnapshot(null, snapshot);

        (int headCode, string headOutput) = await RunGitAsync(root, ["rev-parse", "--verify", "HEAD"], ct);
        string? head = headCode == 0 && !string.IsNullOrWhiteSpace(headOutput) ? headOutput.Trim() : null;
        foreach (GitFileChangeDto change in status.Changes)
            snapshot[change.Path] = new(await GetMissionFileFingerprintAsync(root, change.Path, ct), change.Status, change.IsStaged);
        return new MissionFileSnapshot(head, snapshot);
    }

    /// <summary>Returns only paths whose content changed during one attempt, including new and deleted files.</summary>
    public async Task<IReadOnlyList<MissionAttemptFileDto>> GetMissionAttemptChangedFilesAsync(
        string cwd,
        MissionFileSnapshot before,
        CancellationToken ct = default)
    {
        string root = config.ResolveProjectPath(cwd);
        GitStatusDto status = await GetGitStatusAsync(root, ct);
        if (!status.IsGitRepo) return [];

        Dictionary<string, GitFileChangeDto> currentChanges = status.Changes.ToDictionary(
            change => change.Path,
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        Dictionary<string, string> committedChanges = await GetMissionCommittedPathStatusesAsync(root, before.Commit, ct);
        HashSet<string> paths = new(currentChanges.Keys, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        paths.UnionWith(before.Entries.Keys);
        paths.UnionWith(committedChanges.Keys);
        List<MissionAttemptFileDto> changedFiles = [];
        foreach (string path in paths.OrderBy(value => value, StringComparer.OrdinalIgnoreCase).ThenBy(value => value, StringComparer.Ordinal))
        {
            string fingerprint = await GetMissionFileFingerprintAsync(root, path, ct);
            bool wasPresent = before.Entries.TryGetValue(path, out MissionFileSnapshotEntry? previous);
            currentChanges.TryGetValue(path, out GitFileChangeDto? change);
            if (wasPresent && previous!.Fingerprint.Equals(fingerprint, StringComparison.Ordinal) &&
                previous.Status == change?.Status && previous.IsStaged == change?.IsStaged) continue;
            bool changedInCommit = committedChanges.TryGetValue(path, out string? committedStatus);
            if (!wasPresent && fingerprint.Equals("<missing>", StringComparison.Ordinal) && !changedInCommit && change is null) continue;

            string changedStatus = change?.Status ?? committedStatus ?? (fingerprint.Equals("<missing>", StringComparison.Ordinal) ? "D" : "M");
            bool isUntracked = change is { Status: "A", IsStaged: false } && !wasPresent;
            changedFiles.Add(new MissionAttemptFileDto(path, changedStatus,
                isUntracked ? null : change?.Additions, isUntracked ? null : change?.Deletions));
        }
        return changedFiles;
    }

    private static async Task<Dictionary<string, string>> GetMissionCommittedPathStatusesAsync(string root, string? beforeHead, CancellationToken ct)
    {
        (int currentHeadCode, string currentHeadOutput) = await RunGitAsync(root, ["rev-parse", "--verify", "HEAD"], ct);
        string? currentHead = currentHeadCode == 0 && !string.IsNullOrWhiteSpace(currentHeadOutput) ? currentHeadOutput.Trim() : null;
        Dictionary<string, string> changes = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (currentHead is null || string.Equals(beforeHead, currentHead, StringComparison.Ordinal)) return changes;

        if (beforeHead is not null)
        {
            (int diffCode, string diffOutput) = await RunGitAsync(root,
                ["diff", "--name-status", "-z", "--no-renames", beforeHead, currentHead, "--"], ct);
            if (diffCode == 0) AddNameStatusEntries(changes, diffOutput);
            return changes;
        }

        // An unborn repository has no starting tree. Compare each commit to its parent
        // so changes from every commit made during the attempt are represented.
        (int logCode, string commitOutput) = await RunGitAsync(root, ["rev-list", "--reverse", currentHead], ct);
        if (logCode != 0) return changes;
        foreach (string commit in commitOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            (int diffCode, string diffOutput) = await RunGitAsync(root,
                ["diff-tree", "--root", "--no-commit-id", "--name-status", "-r", "-z", "--no-renames", commit], ct);
            if (diffCode == 0) AddNameStatusEntries(changes, diffOutput);
        }
        return changes;
    }

    private static void AddNameStatusEntries(Dictionary<string, string> changes, string output)
    {
        string[] tokens = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        for (int index = 0; index + 1 < tokens.Length; index += 2)
        {
            string status = tokens[index].Trim();
            string path = tokens[index + 1];
            if (status is "A" or "M" or "D") changes[path] = status;
        }
    }

    private async Task<string> GetMissionFileFingerprintAsync(string root, string relativePath, CancellationToken ct)
    {
        string path = ResolveSafePath(root, relativePath);
        if (!File.Exists(path)) return "<missing>";
        await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        byte[] digest = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexString(digest);
    }

    /// <summary>One changed-file snapshot entry captured before task execution.</summary>
    public sealed record MissionFileSnapshotEntry(string Fingerprint, string Status, bool IsStaged);

    /// <summary>Pre-attempt Git state used to identify content and committed changes caused by one attempt.</summary>
    public sealed record MissionFileSnapshot(string? Commit, IReadOnlyDictionary<string, MissionFileSnapshotEntry> Entries);

    /// <summary>Computes a stable Git candidate fingerprint including tracked and untracked changed file contents.</summary>
    public async Task<(string? Commit, string DiffHash)> GetCandidateFingerprintAsync(string cwd, CancellationToken ct = default)
    {
        string root = config.ResolveProjectPath(cwd);
        GitStatusDto status = await GetGitStatusAsync(root, ct);
        if (!status.IsGitRepo)
            throw new InvalidOperationException("Verification candidates require a Git repository so changes can be identified safely.");

        (int headCode, string headOutput) = await RunGitAsync(root, ["rev-parse", "--verify", "HEAD"], ct);
        string? commit = headCode == 0 && !string.IsNullOrWhiteSpace(headOutput) ? headOutput.Trim() : null;
        StringBuilder trackedDiff = new();
        if (commit is not null)
        {
            (int diffCode, string diff, string error) = await RunGitWithErrorAsync(root, ["diff", "--binary", "HEAD", "--"], ct);
            if (diffCode != 0) throw new InvalidOperationException($"Could not fingerprint the Git candidate: {error.Trim()}");
            trackedDiff.Append(diff);
        }
        else
        {
            (int unstagedCode, string unstaged, string unstagedError) = await RunGitWithErrorAsync(root, ["diff", "--binary", "--"], ct);
            (int stagedCode, string staged, string stagedError) = await RunGitWithErrorAsync(root, ["diff", "--cached", "--binary", "--"], ct);
            if (unstagedCode != 0 || stagedCode != 0)
                throw new InvalidOperationException($"Could not fingerprint the Git candidate: {(unstagedError + " " + stagedError).Trim()}");
            trackedDiff.Append(unstaged).Append(staged);
        }

        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendText(hash, commit ?? "<unborn-head>");
        AppendText(hash, trackedDiff.ToString());
        foreach (GitFileChangeDto change in status.Changes.OrderBy(item => item.Path, StringComparer.Ordinal).ThenBy(item => item.Status, StringComparer.Ordinal))
        {
            AppendText(hash, $"{change.Path}\0{change.Status}\0{change.IsStaged}\0");
            string path = ResolveSafePath(root, change.Path);
            if (!File.Exists(path))
            {
                AppendText(hash, "<missing>\0");
                continue;
            }

            AppendText(hash, "<file>\0");
            await using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            hash.AppendData(BitConverter.GetBytes(file.Length));
            byte[] buffer = new byte[65536];
            int read;
            while ((read = await file.ReadAsync(buffer, ct)) > 0)
                hash.AppendData(buffer.AsSpan(0, read));
            AppendText(hash, "\0</file>\0");
        }
        return (commit, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
    }

    private static void AppendText(IncrementalHash hash, string value)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        hash.AppendData(BitConverter.GetBytes(bytes.Length));
        hash.AppendData(bytes);
    }

    /// <summary>
    /// Lists registered worktrees and their current branch and commit information.
    /// </summary>
    public async Task<IReadOnlyList<GitWorktreeDto>> ListWorktreesAsync(string repoPath, CancellationToken ct = default)
    {
        string root = config.ResolveProjectPath(repoPath);
        (int code, string output) = await RunGitAsync(root, new[] { "worktree", "list", "--porcelain" }, ct);
        if (code != 0 || string.IsNullOrWhiteSpace(output))
            return [];

        List<GitWorktreeDto> result = new();
        string? wtPath = null;
        string? head = null;
        string? branch = null;
        int index = 0;

        void Flush()
        {
            if (wtPath is null) return;
            result.Add(new GitWorktreeDto(Path.GetFullPath(wtPath), branch, head, IsMain: index == 0));
            index++;
            wtPath = null;
            head = null;
            branch = null;
        }

        foreach (string rawLine in output.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line))
            {
                Flush();
                continue;
            }

            if (line.StartsWith("worktree ", StringComparison.Ordinal))
                wtPath = line["worktree ".Length..].Trim();
            else if (line.StartsWith("HEAD ", StringComparison.Ordinal))
                head = line["HEAD ".Length..].Trim();
            else if (line.StartsWith("branch ", StringComparison.Ordinal))
            {
                string rawBranch = line["branch ".Length..].Trim();
                branch = rawBranch.StartsWith("refs/heads/", StringComparison.Ordinal)
                    ? rawBranch["refs/heads/".Length..]
                    : rawBranch;
            }
        }
        Flush();
        return result;
    }
    /// <summary>
    /// Creates a worktree under the configured workspace area for an isolated agent task.
    /// </summary>
    public async Task<GitWorktreeDto> CreateWorktreeAsync(
        string repoPath,
        string branchName,
        string? baseRef = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(branchName))
            throw new InvalidOperationException("Branch name is required.");

        string root = config.ResolveProjectPath(repoPath);
        string cleanBranch = branchName.Trim();
        string safeDirName = new string(cleanBranch
            .Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '-')
            .ToArray()).Trim('-');
        if (string.IsNullOrWhiteSpace(safeDirName))
            safeDirName = $"wt-{Guid.NewGuid().ToString("N")[..6]}";

        string worktreesRoot = Path.Combine(root, ".pocketpilot-worktrees");
        Directory.CreateDirectory(worktreesRoot);
        string targetPath = Path.Combine(worktreesRoot, safeDirName);
        if (Directory.Exists(targetPath))
            targetPath = Path.Combine(worktreesRoot, $"{safeDirName}-{Guid.NewGuid().ToString("N")[..4]}");

        List<string> args = ["worktree", "add", "-b", cleanBranch, targetPath];
        if (!string.IsNullOrWhiteSpace(baseRef))
            args.Add(baseRef.Trim());

        (int code, string stdout, string stderr) = await RunGitWithErrorAsync(root, args.ToArray(), ct);
        if (code != 0)
        {
            // Fallback if branch already exists: attach worktree to existing branch
            (int code2, _, string stderr2) = await RunGitWithErrorAsync(root, ["worktree", "add", targetPath, cleanBranch], ct);
            if (code2 != 0)
                throw new InvalidOperationException($"git worktree add failed: {(string.IsNullOrWhiteSpace(stderr2) ? stderr : stderr2).Trim()}");
        }

        (_, string sha) = await RunGitAsync(targetPath, ["rev-parse", "HEAD"], ct);
        return new GitWorktreeDto(Path.GetFullPath(targetPath), cleanBranch, sha.Trim(), IsMain: false);
    }

    /// <summary>Applies the final recorded task file state to an isolated candidate worktree.</summary>
    public Task ApplyMissionAttemptFilesAsync(string sourceDirectory, string candidateDirectory, IReadOnlyList<MissionAttemptFileDto> files, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        string sourceRoot = config.ResolveProjectPath(sourceDirectory);
        string candidateRoot = config.ResolveProjectPath(candidateDirectory);
        foreach (MissionAttemptFileDto file in files)
        {
            ct.ThrowIfCancellationRequested();
            string relativePath = file.Path?.Trim().Replace('\\', '/') ?? string.Empty;
            if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath) ||
                relativePath.Split('/').Any(segment => segment is ".." or "." || segment.Length == 0))
                throw new InvalidOperationException($"Cannot integrate unsafe path '{file.Path}'. The task outputs were preserved in their original worktree.");

            string sourcePath = ResolveSafePath(sourceRoot, relativePath);
            string candidatePath = ResolveSafePath(candidateRoot, relativePath);
            try
            {
                if (file.Status.Equals("D", StringComparison.OrdinalIgnoreCase))
                {
                    if (File.Exists(candidatePath)) File.Delete(candidatePath);
                    continue;
                }
                if (!File.Exists(sourcePath))
                    throw new FileNotFoundException("The final task output is missing from its source worktree.", sourcePath);
                string? parent = Path.GetDirectoryName(candidatePath);
                if (!string.IsNullOrWhiteSpace(parent)) Directory.CreateDirectory(parent);
                File.Copy(sourcePath, candidatePath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                throw new InvalidOperationException($"Could not integrate '{relativePath}'. The task outputs remain available in their original worktree.", ex);
            }
        }
        return Task.CompletedTask;
    }
    /// <summary>
    /// Removes a worktree after validating it belongs to the selected repository.
    /// </summary>
    public async Task RemoveWorktreeAsync(string repoPath, string worktreePath, bool force = false, CancellationToken ct = default)
    {
        string root = config.ResolveProjectPath(repoPath);
        string target = config.ResolveProjectPath(worktreePath);

        List<string> args = ["worktree", "remove"];
        if (force) args.Add("--force");
        args.Add(target);

        (int code, _, string stderr) = await RunGitWithErrorAsync(root, args.ToArray(), ct);
        if (code != 0)
            throw new InvalidOperationException($"git worktree remove failed: {stderr.Trim()}");
    }

    /// <summary>
    /// Resolves a requested path physically and rejects workspace or allowed-root escapes.
    /// Both the workspace root and target are checked after following existing symbolic links.
    /// </summary>
    private string ResolveSafePath(string cwd, string? relativePath)
    {
        string root = ResolvePhysicalPath(config.ResolveProjectPath(cwd));
        bool rootIsAllowed = config.AllowedRoots.Any(allowedRoot =>
            IsSameOrDescendant(root, ResolvePhysicalPath(allowedRoot)));
        if (!rootIsAllowed)
            throw new InvalidOperationException("Workspace root escapes ALLOWED_ROOTS through a symbolic link.");

        if (string.IsNullOrWhiteSpace(relativePath) || relativePath == ".")
            return root;

        string combined = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!IsSameOrDescendant(combined, root))
        {
            throw new InvalidOperationException("Requested path escapes workspace root.");
        }

        string resolved = ResolvePhysicalPath(combined);
        if (!IsSameOrDescendant(resolved, root))
        {
            throw new InvalidOperationException("Requested path escapes workspace root.");
        }
        return resolved;
    }

    private static bool IsSameOrDescendant(string path, string root)
    {
        StringComparison cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string fullPath = Path.GetFullPath(path);
        string fullRoot = Path.GetFullPath(root);
        string rootPrefix = Path.EndsInDirectorySeparator(fullRoot)
            ? fullRoot
            : fullRoot + Path.DirectorySeparatorChar;
        return string.Equals(fullPath, fullRoot, cmp) || fullPath.StartsWith(rootPrefix, cmp);
    }

    private static string ResolvePhysicalPath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string volumeRoot = Path.GetPathRoot(fullPath)
            ?? throw new InvalidOperationException("Requested path has no filesystem root.");
        string current = volumeRoot;

        foreach (string segment in fullPath[volumeRoot.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = Path.Combine(current, segment);
            FileSystemInfo info = new FileInfo(candidate);
            string? linkTarget = info.LinkTarget;
            if (linkTarget is null)
            {
                info = new DirectoryInfo(candidate);
                linkTarget = info.LinkTarget;
            }

            if (linkTarget is not null)
            {
                FileSystemInfo? resolvedLink = info.ResolveLinkTarget(returnFinalTarget: true);
                if (resolvedLink is null)
                    throw new InvalidOperationException("Requested path contains a broken symbolic link.");
                candidate = Path.GetFullPath(resolvedLink.FullName);
            }

            current = candidate;
        }

        return Path.GetFullPath(current);
    }

    private static async Task<(int ExitCode, string Stdout)> RunGitAsync(string cwd, string[] args, CancellationToken ct)
    {
        (int code, string stdout, _) = await RunGitWithErrorAsync(cwd, args, ct);
        return (code, stdout);
    }

    private static Task<(int ExitCode, string Stdout, string Stderr)> RunGitWithErrorAsync(string cwd, string[] args, CancellationToken ct)
        => RunProcessWithErrorAsync("git", cwd, args, ct);

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcessWithErrorAsync(string fileName, string cwd, string[] args, CancellationToken ct)
    {
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = fileName,
                WorkingDirectory = cwd,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.Environment["GIT_OPTIONAL_LOCKS"] = "0";
            foreach (string name in psi.Environment.Keys.ToArray())
            {
                if (name.StartsWith("GIT_CONFIG_", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("GIT_DIR", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("GIT_WORK_TREE", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("GIT_COMMON_DIR", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("GIT_INDEX_FILE", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("GIT_OBJECT_DIRECTORY", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("GIT_ALTERNATE_OBJECT_DIRECTORIES", StringComparison.OrdinalIgnoreCase))
                    psi.Environment.Remove(name);
            }
            foreach (string arg in args) psi.ArgumentList.Add(arg);

            using Process? p = Process.Start(psi);
            if (p is null) return (-1, "", $"Failed to start {fileName}.");
            Task<string> outTask = p.StandardOutput.ReadToEndAsync(ct);
            Task<string> errTask = p.StandardError.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            return (p.ExitCode, await outTask, await errTask);
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }
}
