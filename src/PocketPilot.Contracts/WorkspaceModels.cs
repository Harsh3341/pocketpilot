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
    string ModifiedContent);
