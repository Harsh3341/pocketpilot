using PocketPilot.Contracts;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionReviewFindingTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pp-findings-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Findings_ArePersistedAndIsolatedByCandidateAndMission()
    {
        using SqliteSessionStore store = new(_directory);
        MissionDto first = store.CreateMission(_directory, "First");
        MissionDto second = store.CreateMission(_directory, "Second");
        MissionReviewFindingDto finding = store.AddMissionReviewFinding(new(first.Id, "candidate-a", "src/main.cs", 17, "Major", "Guard input."));
        store.AddMissionReviewFinding(new(first.Id, "candidate-b", "src/main.cs", 4, "Info", "Different candidate."));

        MissionReviewFindingDto saved = Assert.Single(store.ListMissionReviewFindings(first.Id, "candidate-a"));
        Assert.Equal(finding, saved);
        Assert.Empty(store.ListMissionReviewFindings(second.Id, "candidate-a"));
        Assert.True(store.RemoveMissionReviewFinding(new(first.Id, "candidate-a", finding.Id)));
        Assert.Empty(store.ListMissionReviewFindings(first.Id, "candidate-a"));
        Assert.Single(store.ListMissionReviewFindings(first.Id, "candidate-b"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
