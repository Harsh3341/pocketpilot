namespace PocketPilot.Contracts;
/// <summary>
/// Carries FileEntryDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record FileEntryDto(
    string Name,
    string RelativePath,
    bool IsDirectory,
    long? Size);
/// <summary>
/// Carries FileContentDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record FileContentDto(
    string RelativePath,
    string Content);
/// <summary>
/// Carries GitFileChangeDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record GitFileChangeDto(
    string Path,
    string Status,
    int Additions,
    int Deletions,
    bool IsStaged = false);
/// <summary>
/// Carries GitCommitResultDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record GitCommitResultDto(
    bool Ok,
    string? CommitSha,
    string Message);
/// <summary>
/// Carries GitPushResultDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record GitPushResultDto(
    bool Ok,
    string Message);
/// <summary>
/// Carries CreatePrRequest data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record CreatePrRequest(
    string Cwd,
    string Title,
    string? Body = null,
    string? BaseBranch = null,
    bool Draft = false);
/// <summary>
/// Carries PullRequestCheckDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record PullRequestCheckDto(
    string Name,
    string Status,
    string? Conclusion,
    string? DetailsUrl);
/// <summary>
/// Carries PullRequestInfoDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record PullRequestInfoDto(
    bool Exists,
    int? Number,
    string? Title,
    string? Url,
    string? State,
    IReadOnlyList<PullRequestCheckDto> Checks,
    string? Error = null);
/// <summary>
/// A GitHub review comment or summary that can be returned to an agent.
/// </summary>
public sealed record PullRequestFeedbackItemDto(
    string Id,
    string Kind,
    string Author,
    string Body,
    string? Path = null,
    int? Line = null,
    string? Url = null);
/// <summary>
/// Review feedback currently available for the branch's pull request.
/// </summary>
public sealed record PullRequestFeedbackDto(
    bool Exists,
    int? Number,
    string? Url,
    IReadOnlyList<PullRequestFeedbackItemDto> Items,
    string? Error = null);
/// <summary>
/// Carries GitStatusDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record GitStatusDto(
    bool IsGitRepo,
    string? Branch,
    int TotalAdditions,
    int TotalDeletions,
    IReadOnlyList<GitFileChangeDto> Changes);
/// <summary>
/// Carries GitFileDiffDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record GitFileDiffDto(
    string Path,
    string OriginalContent,
    string ModifiedContent,
    string? BaseRef = null,
    string? TargetRef = null);
/// <summary>
/// Carries GitCommitSummaryDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record GitCommitSummaryDto(
    string Sha,
    string ShortSha,
    string Subject,
    string Author,
    DateTimeOffset Date);
/// <summary>
/// Carries GitWorktreeDto data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record GitWorktreeDto(
    string Path,
    string? Branch,
    string? HeadSha,
    bool IsMain);

/// <summary>One durable snapshot of a workspace Git tree.</summary>
public sealed record WorkspaceCheckpointDto(
    string Id,
    string RepoPath,
    string Label,
    string Branch,
    DateTimeOffset CreatedAt,
    IReadOnlyList<string> Files);

public sealed record CreateWorkspaceCheckpointRequest(string RepoPath, string Label);

public sealed record RestoreWorkspaceCheckpointRequest(
    string RepoPath,
    string CheckpointId,
    IReadOnlyList<string> Files);

/// <summary>
/// Carries CreateWorktreeRequest data between PocketPilot components.
/// Its members form a serialized or in-process contract for callers.
/// </summary>
public sealed record CreateWorktreeRequest(
    string RepoPath,
    string BranchName,
    string? BaseRef = null);
