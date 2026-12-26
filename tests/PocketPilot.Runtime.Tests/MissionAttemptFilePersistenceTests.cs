using Microsoft.Data.Sqlite;
using PocketPilot.Contracts;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionAttemptFilePersistenceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pp-attempt-files-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ChangedFiles_MigrateFromExistingMissionDatabaseAndSurviveReopen()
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

        string attemptId;
        using (SqliteSessionStore store = new(_directory))
        {
            var task = store.AddMissionTask(new("legacy-mission", "Implement", "implementer"));
            var attempt = store.StartMissionAttempt("legacy-mission", task.Id, "codex", null, null, null);
            attemptId = attempt.Id;
            store.SetMissionAttemptChangedFiles(attempt.Id,
            [
                new("src/new-file.cs", "A", 12, 0),
                new("src/changed-file.cs", "M", 8, 3),
                new("docs/removed.md", "D", 0, 7),
            ]);
        }

        using SqliteSessionStore reopened = new(_directory);
        MissionAttemptDto hydrated = Assert.Single(Assert.Single(reopened.GetMission("legacy-mission")!.Tasks).Attempts);
        Assert.Equal(attemptId, hydrated.Id);
        Assert.Equal(
            new[]
            {
                new MissionAttemptFileDto("src/changed-file.cs", "M", 8, 3),
                new MissionAttemptFileDto("docs/removed.md", "D", 0, 7),
                new MissionAttemptFileDto("src/new-file.cs", "A", 12, 0),
            }.OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase),
            hydrated.ChangedFiles.OrderBy(item => item.Path, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void ChangedFiles_ReplaceManifestAtomicallyAndValidateRelativePaths()
    {
        Directory.CreateDirectory(_directory);
        using SqliteSessionStore store = new(_directory);
        var mission = store.CreateMission(Path.Combine(_directory, "workspace"), "Track task changes");
        var task = store.AddMissionTask(new(mission.Id, "Implement", "implementer"));
        var attempt = store.StartMissionAttempt(mission.Id, task.Id, "codex", null, null, null);

        store.SetMissionAttemptChangedFiles(attempt.Id, [new("src/file.cs", "M", 5, 2), new("src/new.cs", "A", 4, 0)]);
        store.SetMissionAttemptChangedFiles(attempt.Id, [new("src/file.cs", "D", 0, 9)]);

        MissionAttemptDto hydrated = Assert.Single(Assert.Single(store.GetMission(mission.Id)!.Tasks).Attempts);
        Assert.Equal([new MissionAttemptFileDto("src/file.cs", "D", 0, 9)], hydrated.ChangedFiles);
        Assert.Throws<ArgumentException>(() => store.SetMissionAttemptChangedFiles(attempt.Id, [new("../outside.txt", "M")]));
        Assert.Throws<ArgumentException>(() => store.SetMissionAttemptChangedFiles(attempt.Id, [new("C:/outside.txt", "M")]));
        Assert.Throws<ArgumentException>(() => store.SetMissionAttemptChangedFiles(attempt.Id, [new("src/file.cs", "M", -1, 0)]));
    }

    public void Dispose() { try { Directory.Delete(_directory, recursive: true); } catch { } }
}
