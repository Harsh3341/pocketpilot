namespace PocketPilot.Contracts;

public sealed record FileEntryDto(
    string Name,
    string RelativePath,
    bool IsDirectory,
    long? Size);

public sealed record FileContentDto(
    string RelativePath,
    string Content);

public sealed record GitFileChangeDto(
    string Path,
    string Status,
    int Additions,
    int Deletions,
    bool IsStaged = false);

public sealed record GitCommitResultDto(
    bool Ok,
    string? CommitSha,
    string Message);

public sealed record GitPushResultDto(
    bool Ok,
    string Message);

public sealed record CreatePrRequest(
    string Cwd,
    string Title,
    string? Body = null,
    string? BaseBranch = null,
    bool Draft = false);

public sealed record PullRequestCheckDto(
    string Name,
    string Status,
    string? Conclusion,
    string? DetailsUrl);

public sealed record PullRequestInfoDto(
    bool Exists,
    int? Number,
    string? Title,
    string? Url,
    string? State,
    IReadOnlyList<PullRequestCheckDto> Checks,
    string? Error = null);

public sealed record GitStatusDto(
    bool IsGitRepo,
    string? Branch,
    int TotalAdditions,
    int TotalDeletions,
    IReadOnlyList<GitFileChangeDto> Changes);

public sealed record GitFileDiffDto(
    string Path,
    string OriginalContent,
    string ModifiedContent,
    string? BaseRef = null,
    string? TargetRef = null);

public sealed record GitCommitSummaryDto(
    string Sha,
    string ShortSha,
    string Subject,
    string Author,
    DateTimeOffset Date);

public sealed record GitWorktreeDto(
    string Path,
    string? Branch,
    string? HeadSha,
    bool IsMain);

public sealed record CreateWorktreeRequest(
    string RepoPath,
    string BranchName,
    string? BaseRef = null);
