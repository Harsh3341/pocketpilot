using Microsoft.Data.Sqlite;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class MissionSchemaMigrationTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "pp-mission-migration-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void ExistingMissionRows_ArePreservedWhenSourceSessionColumnIsAdded()
    {
        Directory.CreateDirectory(_directory);
        string database = Path.Combine(_directory, "pocketpilot.db");
        using (SqliteConnection connection = new(new SqliteConnectionStringBuilder { DataSource = database }.ToString()))
        {
            connection.Open();
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE missions(id TEXT PRIMARY KEY, request_id TEXT UNIQUE, workspace_path TEXT NOT NULL, goal TEXT NOT NULL, status TEXT NOT NULL, mode TEXT NOT NULL, created_at TEXT NOT NULL, updated_at TEXT NOT NULL, sequence INTEGER NOT NULL DEFAULT 0, base_commit TEXT, error TEXT); INSERT INTO missions(id,workspace_path,goal,status,mode,created_at,updated_at) VALUES('old-mission','C:/work','Keep existing','Draft','Auto','2026-01-01T00:00:00+00:00','2026-01-01T00:00:00+00:00');";
            command.ExecuteNonQuery();
        }

        using SqliteSessionStore store = new(_directory);
        var mission = store.GetMission("old-mission");
        Assert.NotNull(mission);
        Assert.Equal("Keep existing", mission.Goal);
        Assert.Null(mission.SourceSessionId);
    }

    public void Dispose() { try { Directory.Delete(_directory, recursive: true); } catch { } }
}
