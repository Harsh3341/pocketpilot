using Microsoft.Data.Sqlite;
using PocketPilot.Contracts;

namespace PocketPilot.Runtime.Persistence;

/// <summary>Stores explicitly retained context in the runtime database. Findings are visible only to their task and its dependents.</summary>
public sealed class MissionContextStore
{
    public const int MaximumContentLength = 4096;
    public const int MaximumSourceLength = 512;
    public const int MaximumResultCount = 50;
    public const int MaximumResultCharacters = 16000;
    private readonly string _connectionString;
    private readonly TimeProvider _clock;

    public MissionContextStore(string databasePath, TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(databasePath),
            Mode = SqliteOpenMode.ReadWrite,
            Cache = SqliteCacheMode.Shared,
            Pooling = false
        }.ToString();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS mission_context (
                id TEXT PRIMARY KEY,
                workspace_path TEXT NOT NULL,
                mission_id TEXT REFERENCES missions(id) ON DELETE CASCADE,
                task_id TEXT REFERENCES mission_tasks(id) ON DELETE CASCADE,
                kind TEXT NOT NULL,
                source TEXT NOT NULL,
                content TEXT NOT NULL,
                updated_ms INTEGER NOT NULL,
                expires_ms INTEGER NOT NULL,
                CHECK ((kind = 'Convention' AND mission_id IS NULL AND task_id IS NULL)
                    OR (kind = 'Decision' AND mission_id IS NOT NULL AND task_id IS NULL)
                    OR (kind = 'Finding' AND mission_id IS NOT NULL AND task_id IS NOT NULL))
            );
            CREATE INDEX IF NOT EXISTS idx_mission_context_scope
                ON mission_context(workspace_path, mission_id, task_id, expires_ms);
            """;
        command.ExecuteNonQuery();
    }

    public MissionContextEntry Add(string missionId, MissionContextKind kind, string source,
        string content, string? taskId = null, TimeSpan? lifetime = null)
    {
        ValidateText(source, MaximumSourceLength, nameof(source));
        ValidateText(content, MaximumContentLength, nameof(content));
        TimeSpan ttl = ValidateLifetime(lifetime);
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        string workspace = ResolveWorkspace(connection, transaction, missionId);
        if (kind == MissionContextKind.Finding)
            RequireTask(connection, transaction, missionId, taskId);
        else if (taskId is not null)
            throw new ArgumentException("Only findings can be scoped to a task.", nameof(taskId));
        string id = Guid.NewGuid().ToString("N");
        var now = _clock.GetUtcNow();
        string? scopeMission = kind == MissionContextKind.Convention ? null : missionId;
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO mission_context(id,workspace_path,mission_id,task_id,kind,source,content,updated_ms,expires_ms)
            VALUES($id,$workspace,$mission,$task,$kind,$source,$content,$updated,$expires);
            """;
        insert.Parameters.AddWithValue("$id", id);
        insert.Parameters.AddWithValue("$workspace", workspace);
        insert.Parameters.AddWithValue("$mission", (object?)scopeMission ?? DBNull.Value);
        insert.Parameters.AddWithValue("$task", (object?)taskId ?? DBNull.Value);
        insert.Parameters.AddWithValue("$kind", kind.ToString());
        insert.Parameters.AddWithValue("$source", source.Trim());
        insert.Parameters.AddWithValue("$content", content.Trim());
        insert.Parameters.AddWithValue("$updated", now.ToUnixTimeMilliseconds());
        insert.Parameters.AddWithValue("$expires", (now + ttl).ToUnixTimeMilliseconds());
        insert.ExecuteNonQuery();
        transaction.Commit();
        return new(id, workspace, scopeMission, taskId, kind, source.Trim(), content.Trim(),
            DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds()),
            DateTimeOffset.FromUnixTimeMilliseconds((now + ttl).ToUnixTimeMilliseconds()));
    }

    /// <summary>Returns workspace conventions, mission decisions and findings from the task's dependency chain.</summary>
    public IReadOnlyList<MissionContextEntry> Retrieve(string missionId, string? taskId = null,
        int limit = 20, int maxCharacters = MaximumResultCharacters, bool includeExpired = false)
        => RetrieveCore(missionId, taskId, limit, maxCharacters, includeExpired, inspectAllTasks: false);

    /// <summary>Lists retained entries for inspection, including expired findings from every task in this mission.</summary>
    public IReadOnlyList<MissionContextEntry> Inspect(string missionId,
        int limit = MaximumResultCount, int maxCharacters = MaximumResultCharacters)
        => RetrieveCore(missionId, null, limit, maxCharacters, includeExpired: true, inspectAllTasks: true);

    private IReadOnlyList<MissionContextEntry> RetrieveCore(string missionId, string? taskId,
        int limit, int maxCharacters, bool includeExpired, bool inspectAllTasks)
    {
        if (limit is < 1 or > MaximumResultCount) throw new ArgumentOutOfRangeException(nameof(limit));
        if (maxCharacters is < 1 or > MaximumResultCharacters) throw new ArgumentOutOfRangeException(nameof(maxCharacters));
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        string workspace = ResolveWorkspace(connection, transaction, missionId);
        HashSet<string> tasks = GetTaskScope(connection, transaction, missionId, taskId);
        using var query = connection.CreateCommand();
        query.Transaction = transaction;
        query.CommandText = """
            SELECT id,workspace_path,mission_id,task_id,kind,source,content,updated_ms,expires_ms
            FROM mission_context
            WHERE workspace_path=$workspace AND (mission_id IS NULL OR mission_id=$mission)
              AND ($all=1 OR expires_ms>$now)
            ORDER BY updated_ms DESC,id DESC;
            """;
        query.Parameters.AddWithValue("$workspace", workspace);
        query.Parameters.AddWithValue("$mission", missionId);
        query.Parameters.AddWithValue("$all", includeExpired ? 1 : 0);
        query.Parameters.AddWithValue("$now", _clock.GetUtcNow().ToUnixTimeMilliseconds());
        using var reader = query.ExecuteReader();
        List<MissionContextEntry> entries = [];
        int characters = 0;
        while (reader.Read() && entries.Count < limit)
        {
            var entry = Read(reader);
            if (!inspectAllTasks && entry.TaskId is not null && !tasks.Contains(entry.TaskId)) continue;
            int size = entry.Source.Length + entry.Content.Length;
            if (characters + size > maxCharacters) continue;
            entries.Add(entry);
            characters += size;
        }
        return entries;
    }

    /// <summary>Corrects an entry while preserving its scope and source. Expiry is renewed from the correction time.</summary>
    public bool Correct(string missionId, string id, string content, TimeSpan? lifetime = null)
    {
        ValidateText(content, MaximumContentLength, nameof(content));
        TimeSpan ttl = ValidateLifetime(lifetime);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        string workspace = ResolveWorkspace(connection, transaction, missionId);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE mission_context SET content=$content,updated_ms=$updated,expires_ms=$expires
            WHERE id=$id AND workspace_path=$workspace AND (mission_id IS NULL OR mission_id=$mission);
            """;
        var now = _clock.GetUtcNow();
        command.Parameters.AddWithValue("$content", content.Trim());
        command.Parameters.AddWithValue("$updated", now.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$expires", (now + ttl).ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$workspace", workspace);
        command.Parameters.AddWithValue("$mission", missionId);
        bool changed = command.ExecuteNonQuery() == 1;
        transaction.Commit();
        return changed;
    }

    public bool Remove(string missionId, string id)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        string workspace = ResolveWorkspace(connection, transaction, missionId);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM mission_context WHERE id=$id AND workspace_path=$workspace
                AND (mission_id IS NULL OR mission_id=$mission);
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$workspace", workspace);
        command.Parameters.AddWithValue("$mission", missionId);
        bool changed = command.ExecuteNonQuery() == 1;
        transaction.Commit();
        return changed;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
        command.ExecuteNonQuery();
        return connection;
    }

    private static string ResolveWorkspace(SqliteConnection connection, SqliteTransaction transaction, string missionId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT workspace_path FROM missions WHERE id=$id;";
        command.Parameters.AddWithValue("$id", missionId);
        return command.ExecuteScalar() as string ?? throw new InvalidOperationException("Mission was not found.");
    }

    private static void RequireTask(SqliteConnection connection, SqliteTransaction transaction, string missionId, string? taskId)
    {
        if (taskId is null) throw new ArgumentException("A finding requires a task.", nameof(taskId));
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT 1 FROM mission_tasks WHERE id=$task AND mission_id=$mission;";
        command.Parameters.AddWithValue("$task", taskId);
        command.Parameters.AddWithValue("$mission", missionId);
        if (command.ExecuteScalar() is null) throw new InvalidOperationException("Task was not found in this mission.");
    }

    private static HashSet<string> GetTaskScope(SqliteConnection connection, SqliteTransaction transaction, string missionId, string? taskId)
    {
        HashSet<string> scope = new(StringComparer.Ordinal);
        if (taskId is null) return scope;
        RequireTask(connection, transaction, missionId, taskId);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT id,depends_on_json FROM mission_tasks WHERE mission_id=$mission;";
        command.Parameters.AddWithValue("$mission", missionId);
        using var reader = command.ExecuteReader();
        Dictionary<string, string[]> dependencies = new(StringComparer.Ordinal);
        while (reader.Read())
            dependencies[reader.GetString(0)] = System.Text.Json.JsonSerializer.Deserialize<string[]>(reader.GetString(1)) ?? [];
        Stack<string> pending = new();
        pending.Push(taskId);
        while (pending.TryPop(out string? next))
        {
            if (!scope.Add(next)) continue;
            if (dependencies.TryGetValue(next, out string[]? parents))
                foreach (string parent in parents) pending.Push(parent);
        }
        return scope;
    }

    private static MissionContextEntry Read(SqliteDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetString(3), Enum.Parse<MissionContextKind>(reader.GetString(4)),
        reader.GetString(5), reader.GetString(6), DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(7)),
        DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(8)));

    private static void ValidateText(string value, int maximum, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > maximum)
            throw new ArgumentException($"Text must contain 1 to {maximum} characters.", name);
    }

    private static TimeSpan ValidateLifetime(TimeSpan? lifetime)
    {
        TimeSpan value = lifetime ?? TimeSpan.FromDays(30);
        if (value < TimeSpan.FromSeconds(1) || value > TimeSpan.FromDays(90))
            throw new ArgumentOutOfRangeException(nameof(lifetime));
        return value;
    }
}
