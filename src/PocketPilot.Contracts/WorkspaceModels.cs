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
    int Deletions);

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
