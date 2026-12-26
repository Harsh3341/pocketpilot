using Microsoft.Data.Sqlite;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionVerificationPersistenceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pp-mission-checks-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Checks_PersistCandidateIdentityStatusesAndTimestampsAcrossReopen()
    {
        Directory.CreateDirectory(_directory);
        string missionId;
        DateTimeOffset startedAt = DateTimeOffset.Parse("2026-12-26T10:00:00+00:00");
        using (SqliteSessionStore store = new(_directory))
        {
            var mission = store.CreateMission(Path.Combine(_directory, "workspace"), "Verify the feature");
            missionId = mission.Id;
            var passed = store.AddMissionVerificationCheck(new(
                mission.Id, "candidate-a1b2c3", "dotnet test", Path.Combine(_directory, "worktree"), "Passed", 0,
                startedAt, startedAt.AddMinutes(2), "All tests passed."));
            var skipped = store.AddMissionVerificationCheck(new(
                mission.Id, "candidate-a1b2c3", "npm test", Path.Combine(_directory, "worktree"), "Skipped",
                SanitizedOutput: "No npm test script was configured."));
            store.AddMissionVerificationCheck(new(
                mission.Id, "candidate-newrev", "dotnet build", Path.Combine(_directory, "worktree"), "Unrun"));

            Assert.Equal("Passed", passed.Status);
            Assert.Equal(0, passed.ExitCode);
            Assert.Equal(startedAt, passed.StartedAt);
            Assert.Equal(startedAt.AddMinutes(2), passed.CompletedAt);
            Assert.Equal(Path.GetFullPath(Path.Combine(_directory, "worktree")), passed.WorkingDirectory);
            Assert.Equal("Skipped", skipped.Status);
            Assert.Null(skipped.ExitCode);
        }

        using SqliteSessionStore reopened = new(_directory);
        var candidateChecks = reopened.ListMissionVerificationChecks(missionId, "candidate-a1b2c3");
        Assert.Equal(2, candidateChecks.Count);
        Assert.Equal(new[] { "Passed", "Skipped" }, candidateChecks.Select(check => check.Status));
        Assert.Equal("All tests passed.", candidateChecks[0].SanitizedOutput);
        Assert.Equal("No npm test script was configured.", candidateChecks[1].SanitizedOutput);
        var allCandidates = reopened.ListMissionVerificationChecks(missionId);
        Assert.Equal(new[] { "candidate-a1b2c3", "candidate-a1b2c3", "candidate-newrev" }, allCandidates.Select(check => check.CandidateId));
        Assert.Equal("Unrun", allCandidates[2].Status);
        Assert.Null(allCandidates[2].StartedAt);
        Assert.Equal(3, reopened.GetMission(missionId)!.VerificationChecks.Count);
    }

    [Fact]
    public void ExistingMissionDatabase_CreatesVerificationTableAndRetainsMissionRows()
    {
        Directory.CreateDirectory(_directory);
        string database = Path.Combine(_directory, "pocketpilot.db");
        using (SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = database }.ToString()))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE missions(id TEXT PRIMARY KEY, request_id TEXT UNIQUE, workspace_path TEXT NOT NULL, goal TEXT NOT NULL, status TEXT NOT NULL, mode TEXT NOT NULL, created_at TEXT NOT NULL, updated_at TEXT NOT NULL, sequence INTEGER NOT NULL DEFAULT 0, base_commit TEXT, error TEXT); INSERT INTO missions(id,workspace_path,goal,status,mode,created_at,updated_at) VALUES('legacy-mission','C:/work','Legacy feature','Pending','Auto','2026-12-26T00:00:00+00:00','2026-12-26T00:00:00+00:00');";
            command.ExecuteNonQuery();
        }

        using (SqliteSessionStore store = new(_directory))
        {
            var legacy = store.GetMission("legacy-mission");
            Assert.NotNull(legacy);
            Assert.Equal("Legacy feature", legacy.Goal);
            var check = store.AddMissionVerificationCheck(new(
                legacy.Id, "candidate-legacy", "dotnet test", "C:/work", "Failed", 1,
                SanitizedOutput: "One test failed."));
            Assert.Equal("Failed", Assert.Single(store.ListMissionVerificationChecks(legacy.Id)).Status);
            Assert.Equal("candidate-legacy", check.CandidateId);
        }

        using SqliteSessionStore reopened = new(_directory);
        Assert.Equal("Legacy feature", reopened.GetMission("legacy-mission")!.Goal);
        Assert.Single(reopened.ListMissionVerificationChecks("legacy-mission"));
        Assert.Single(reopened.GetMission("legacy-mission")!.VerificationChecks);
    }

    [Fact]
    public void AddVerificationCheck_RejectsInvalidStatusAndReverseTimestamps()
    {
        Directory.CreateDirectory(_directory);
        using SqliteSessionStore store = new(_directory);
        var mission = store.CreateMission(Path.Combine(_directory, "workspace"), "Verify the feature");
        Assert.Throws<ArgumentException>(() => store.AddMissionVerificationCheck(new(
            mission.Id, "candidate", "dotnet test", _directory, "Unknown")));
        Assert.Throws<ArgumentException>(() => store.AddMissionVerificationCheck(new(
            mission.Id, "candidate", "dotnet test", _directory, "Passed", StartedAt: DateTimeOffset.UtcNow,
            CompletedAt: DateTimeOffset.UtcNow.AddMinutes(-1))));
    }

    public void Dispose() { try { Directory.Delete(_directory, recursive: true); } catch { } }
}
