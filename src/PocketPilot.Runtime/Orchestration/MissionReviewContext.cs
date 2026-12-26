using System.Text;
using PocketPilot.Contracts;

namespace PocketPilot.Runtime.Orchestration;

/// <summary>Builds bounded review context from the candidate manifest.</summary>
public sealed class MissionReviewContext(WorkspaceFileGitService files)
{
    public async Task<string> BuildAsync(MissionDto mission, int maxChars = 48000, CancellationToken ct = default)
    {
        MissionIntegrationCandidateDto candidate = mission.IntegrationCandidate
            ?? throw new InvalidOperationException("Build an integration candidate before requesting review.");
        if (candidate.Status != "Ready" || string.IsNullOrWhiteSpace(candidate.WorkingDirectory)
            || string.IsNullOrWhiteSpace(mission.BaseCommit))
            throw new InvalidOperationException("Review requires a ready candidate and a base commit.");
        if (maxChars < 1024) throw new ArgumentOutOfRangeException(nameof(maxChars));

        StringBuilder result = new();
        result.AppendLine("Review the candidate against the mission goal and acceptance checks.");
        result.AppendLine($"Goal: {mission.Goal}");
        foreach (MissionTaskDto task in mission.Tasks)
        {
            result.AppendLine($"Task {task.Name}");
            foreach (string check in task.RequiredChecks) result.AppendLine($"Acceptance check: {check}");
        }
        result.AppendLine("Report findings with file paths, lines and severity. Keep findings separate from automated check results.");
        int included = 0;
        foreach (MissionAttemptFileDto file in candidate.Files)
        {
            GitFileDiffDto diff = await files.GetGitFileDiffAsync(candidate.WorkingDirectory, file.Path, mission.BaseCommit, ct: ct);
            string section = $"\nFile {file.Path} ({file.Status})\nBase content:\n{diff.OriginalContent}\nCandidate content:\n{diff.ModifiedContent}\n";
            if (result.Length + section.Length > maxChars - 120) break;
            result.Append(section);
            included++;
        }
        result.AppendLine($"Coverage: {included} of {candidate.Files.Count} files.");
        if (included < candidate.Files.Count)
            result.AppendLine("Review is incomplete. Inspect remaining files in the candidate workspace before approving.");
        return result.ToString();
    }
}
