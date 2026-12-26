using System.Text;
using PocketPilot.Contracts;

namespace PocketPilot.Runtime.Orchestration;

/// <summary>Builds bounded review context from the candidate manifest.</summary>
public sealed class MissionReviewContext(WorkspaceFileGitService files)
{
    public async Task<string> BuildAsync(MissionDto mission, int maxChars = 48000, CancellationToken ct = default, int page = 1)
    {
        MissionIntegrationCandidateDto candidate = mission.IntegrationCandidate
            ?? throw new InvalidOperationException("Build an integration candidate before requesting review.");
        if (candidate.Status != "Ready" || string.IsNullOrWhiteSpace(candidate.WorkingDirectory)
            || string.IsNullOrWhiteSpace(mission.BaseCommit))
            throw new InvalidOperationException("Review requires a ready candidate and a base commit.");
        if (maxChars < 1024) throw new ArgumentOutOfRangeException(nameof(maxChars));
        if (page < 1) throw new ArgumentOutOfRangeException(nameof(page));

        StringBuilder result = new();
        result.AppendLine("Review the candidate against the mission goal and acceptance checks.");
        result.AppendLine($"Goal: {mission.Goal}");
        foreach (MissionTaskDto task in mission.Tasks)
        {
            result.AppendLine($"Task {task.Name}");
            foreach (string check in task.RequiredChecks) result.AppendLine($"Acceptance check: {check}");
        }
        result.AppendLine("Report findings with file paths, lines and severity. Keep findings separate from automated check results.");
        if (result.Length > maxChars / 3) result.Length = maxChars / 3;
        int capacity = maxChars - result.Length - 200;
        int currentPage = 1, used = 0;
        HashSet<string> included = new(StringComparer.Ordinal);
        foreach (MissionAttemptFileDto file in candidate.Files)
        {
            GitFileDiffDto diff = await files.GetGitFileDiffAsync(candidate.WorkingDirectory, file.Path, mission.BaseCommit, ct: ct);
            string content = $"Base content:\n{diff.OriginalContent}\nCandidate content:\n{diff.ModifiedContent}\n";
            int chunkSize = Math.Max(1, Math.Min(12000, capacity - 160 - file.Path.Length));
            for (int offset = 0; offset < content.Length; offset += chunkSize)
            {
                string section = $"\nFile {file.Path} ({file.Status}), offset {offset}\n" +
                    content.Substring(offset, Math.Min(chunkSize, content.Length - offset)) + "\n";
                if (section.Length > capacity) throw new InvalidOperationException("A candidate path is too long for review context.");
                if (used + section.Length > capacity) { currentPage++; used = 0; }
                used += section.Length;
                if (currentPage == page) { result.Append(section); included.Add(file.Path); }
            }
        }
        if (page > currentPage) throw new ArgumentOutOfRangeException(nameof(page), $"Review has {currentPage} pages.");
        result.AppendLine($"Review page {page} of {currentPage}. Coverage: {included.Count} of {candidate.Files.Count} files.");
        if (currentPage > 1)
            result.AppendLine("Review all pages before approving. Individual files may span pages.");
        return result.ToString();
    }
}
