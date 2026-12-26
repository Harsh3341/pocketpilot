using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PocketPilot.Contracts;
using PocketPilot.Core;
using PocketPilot.Runtime.Orchestration;

namespace PocketPilot.Runtime.Persistence;

/// <summary>
/// Stores workspaces, sessions, turns, decisions, usage, and channel bindings in SQLite.
/// Public operations serialize access through the instance lock and open short-lived connections.
/// DTO readers tolerate nullable fields introduced by older database schemas.
/// </summary>
public sealed class SqliteSessionStore : IDisposable
{
    private readonly string _connectionString;
    private readonly object _lock = new();
    private static readonly JsonSerializerOptions UsageJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };
    private static readonly JsonSerializerOptions PlanJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };
    /// <summary>
    /// Gets the absolute path of the SQLite database owned by this store.
    /// </summary>
    public string DatabasePath { get; }
    /// <summary>
    /// Opens or creates the database under the supplied data directory.
    /// Applies schema creation and migrations before the store is used.
    /// The directory path is normalized to an absolute path.
    /// </summary>
    public SqliteSessionStore(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        DatabasePath = Path.Combine(Path.GetFullPath(dataDir), "pocketpilot.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = false,
        }.ToString();

        InitializeSchema();
    }

    private SqliteConnection OpenConnection()
    {
        SqliteConnection conn = new SqliteConnection(_connectionString);
        conn.Open();
        using SqliteCommand pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON; PRAGMA journal_mode = WAL; PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return conn;
    }

    private void InitializeSchema()
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS metadata (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS missions (
                    id TEXT PRIMARY KEY,
                    request_id TEXT UNIQUE,
                    workspace_path TEXT NOT NULL,
                    goal TEXT NOT NULL,
                    status TEXT NOT NULL,
                    mode TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    sequence INTEGER NOT NULL DEFAULT 0,
                    base_commit TEXT,
                    error TEXT,
                    max_concurrency INTEGER NOT NULL DEFAULT 1
                );
                CREATE INDEX IF NOT EXISTS idx_missions_workspace_status ON missions(workspace_path, status, updated_at);
                CREATE TABLE IF NOT EXISTS mission_integration_candidates (
                    mission_id TEXT PRIMARY KEY REFERENCES missions(id) ON DELETE CASCADE,
                    working_directory TEXT,
                    status TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    files_json TEXT NOT NULL,
                    error TEXT
                );
                CREATE TABLE IF NOT EXISTS mission_tasks (
                    id TEXT PRIMARY KEY,
                    mission_id TEXT NOT NULL REFERENCES missions(id) ON DELETE CASCADE,
                    name TEXT NOT NULL,
                    role TEXT NOT NULL,
                    status TEXT NOT NULL,
                    depends_on_json TEXT NOT NULL,
                    write_scope_json TEXT NOT NULL,
                    required_checks_json TEXT NOT NULL,
                    summary TEXT
                );
                CREATE INDEX IF NOT EXISTS idx_mission_tasks_mission ON mission_tasks(mission_id);
                CREATE TABLE IF NOT EXISTS mission_task_estimates (
                    task_id TEXT PRIMARY KEY REFERENCES mission_tasks(id) ON DELETE CASCADE,
                    estimated_minutes INTEGER NOT NULL
                );
                CREATE TABLE IF NOT EXISTS mission_review_findings (
                    id TEXT PRIMARY KEY,
                    mission_id TEXT NOT NULL REFERENCES missions(id) ON DELETE CASCADE,
                    candidate_id TEXT NOT NULL,
                    path TEXT NOT NULL,
                    line INTEGER NOT NULL,
                    severity TEXT NOT NULL,
                    message TEXT NOT NULL,
                    created_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_mission_review_findings_candidate
                    ON mission_review_findings(mission_id,candidate_id);
                CREATE TABLE IF NOT EXISTS mission_attempts (
                    id TEXT PRIMARY KEY,
                    task_id TEXT NOT NULL REFERENCES mission_tasks(id) ON DELETE CASCADE,
                    number INTEGER NOT NULL,
                    provider TEXT NOT NULL,
                    status TEXT NOT NULL,
                    started_at TEXT NOT NULL,
                    session_id TEXT,
                    turn_id TEXT,
                    worktree_path TEXT,
                    completed_at TEXT,
                    failure TEXT
                );
                CREATE INDEX IF NOT EXISTS idx_mission_attempts_task ON mission_attempts(task_id, number);
                CREATE TABLE IF NOT EXISTS mission_attempt_files (
                    attempt_id TEXT NOT NULL REFERENCES mission_attempts(id) ON DELETE CASCADE,
                    path TEXT NOT NULL,
                    status TEXT NOT NULL,
                    additions INTEGER,
                    deletions INTEGER,
                    PRIMARY KEY (attempt_id, path)
                );
                CREATE INDEX IF NOT EXISTS idx_mission_attempt_files_path ON mission_attempt_files(path, attempt_id);
                CREATE TABLE IF NOT EXISTS mission_evidence (
                    id TEXT PRIMARY KEY,
                    mission_id TEXT NOT NULL REFERENCES missions(id) ON DELETE CASCADE,
                    kind TEXT NOT NULL,
                    status TEXT NOT NULL,
                    revision TEXT NOT NULL,
                    recorded_at TEXT NOT NULL,
                    task_id TEXT,
                    attempt_id TEXT,
                    description TEXT,
                    exit_code INTEGER
                );
                CREATE TABLE IF NOT EXISTS mission_verification_checks (
                    id TEXT PRIMARY KEY,
                    mission_id TEXT NOT NULL REFERENCES missions(id) ON DELETE CASCADE,
                    candidate_id TEXT NOT NULL,
                    command TEXT NOT NULL,
                    working_directory TEXT NOT NULL,
                    status TEXT NOT NULL CHECK(status IN ('Passed','Failed','Skipped','Unrun')),
                    exit_code INTEGER,
                    started_at TEXT,
                    completed_at TEXT,
                    recorded_at TEXT NOT NULL,
                    sanitized_output TEXT
                );
                CREATE INDEX IF NOT EXISTS idx_mission_verification_candidate ON mission_verification_checks(mission_id,candidate_id,recorded_at);
                CREATE TABLE IF NOT EXISTS mission_events (
                    mission_id TEXT NOT NULL REFERENCES missions(id) ON DELETE CASCADE,
                    sequence INTEGER NOT NULL,
                    kind TEXT NOT NULL,
                    status TEXT NOT NULL,
                    message TEXT NOT NULL,
                    task_id TEXT,
                    created_at TEXT NOT NULL,
                    PRIMARY KEY (mission_id, sequence)
                );
                CREATE INDEX IF NOT EXISTS idx_mission_events_created ON mission_events(mission_id, created_at, sequence);

                CREATE TABLE IF NOT EXISTS workspaces (
                    id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    root_path TEXT NOT NULL UNIQUE,
                    created_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS sessions (
                    id TEXT PRIMARY KEY,
                    short_id TEXT NOT NULL UNIQUE,
                    workspace_id TEXT NOT NULL REFERENCES workspaces(id),
                    provider TEXT NOT NULL,
                    cwd TEXT NOT NULL,
                    engine_session_id TEXT,
                    title TEXT NOT NULL,
                    status TEXT NOT NULL DEFAULT 'idle',
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_sessions_workspace ON sessions(workspace_id);
                CREATE INDEX IF NOT EXISTS idx_sessions_provider_engine ON sessions(provider, engine_session_id);

                CREATE TABLE IF NOT EXISTS channel_bindings (
                    channel_type TEXT NOT NULL,
                    channel_peer_id TEXT NOT NULL,
                    session_id TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
                    is_active INTEGER NOT NULL DEFAULT 0,
                    bound_at TEXT NOT NULL,
                    PRIMARY KEY (channel_type, channel_peer_id, session_id)
                );

                CREATE TABLE IF NOT EXISTS turns (
                    id TEXT PRIMARY KEY,
                    session_id TEXT NOT NULL REFERENCES sessions(id) ON DELETE CASCADE,
                    prompt TEXT NOT NULL,
                    status TEXT NOT NULL,
                    assistant_text TEXT,
                    error TEXT,
                    started_at TEXT NOT NULL,
                    completed_at TEXT
                );

                CREATE INDEX IF NOT EXISTS idx_turns_session ON turns(session_id, started_at);

                CREATE TABLE IF NOT EXISTS task_plans (
                    session_id TEXT PRIMARY KEY REFERENCES sessions(id) ON DELETE CASCADE,
                    items_json TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS workspace_checkpoints (
                    id TEXT PRIMARY KEY,
                    repo_path TEXT NOT NULL,
                    label TEXT NOT NULL,
                    branch TEXT NOT NULL,
                    tree_sha TEXT NOT NULL,
                    created_at TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_workspace_checkpoints_repo ON workspace_checkpoints(repo_path, created_at DESC);

                CREATE TABLE IF NOT EXISTS decisions (
                    id TEXT PRIMARY KEY,
                    session_id TEXT REFERENCES sessions(id) ON DELETE SET NULL,
                    turn_id TEXT REFERENCES turns(id) ON DELETE SET NULL,
                    kind TEXT NOT NULL,
                    source TEXT NOT NULL,
                    cwd TEXT NOT NULL,
                    tool_name TEXT NOT NULL,
                    payload_json TEXT NOT NULL,
                    status TEXT NOT NULL,
                    resolved_by TEXT,
                    resolution_json TEXT,
                    created_at TEXT NOT NULL,
                    resolved_at TEXT
                );

                CREATE TABLE IF NOT EXISTS approval_rules (
                    id TEXT PRIMARY KEY,
                    workspace_path TEXT NOT NULL,
                    tool_name TEXT NOT NULL,
                    pattern TEXT,
                    created_at TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS idx_approval_rules_ws ON approval_rules(workspace_path, tool_name);

                CREATE TABLE IF NOT EXISTS village_districts (
                    id TEXT PRIMARY KEY,
                    slug TEXT NOT NULL UNIQUE,
                    name TEXT NOT NULL,
                    role TEXT NOT NULL,
                    category TEXT NOT NULL,
                    provider TEXT NOT NULL,
                    system_prompt TEXT NOT NULL,
                    keywords_json TEXT NOT NULL,
                    grid_x INTEGER NOT NULL,
                    grid_y INTEGER NOT NULL,
                    level INTEGER NOT NULL DEFAULT 1,
                    missions_completed INTEGER NOT NULL DEFAULT 0,
                    is_town_hall INTEGER NOT NULL DEFAULT 0,
                    active_session_id TEXT
                );
                """;
            cmd.ExecuteNonQuery();

            EnsureColumnExists(conn, "sessions", "permission_mode", "TEXT NOT NULL DEFAULT 'Supervised'");
            EnsureColumnExists(conn, "sessions", "task_mode", "TEXT NOT NULL DEFAULT 'Build'");
            EnsureColumnExists(conn, "sessions", "context_handoff", "TEXT");
            EnsureColumnExists(conn, "missions", "source_session_id", "TEXT");
            EnsureColumnExists(conn, "missions", "baseline_status_json", "TEXT");
            EnsureColumnExists(conn, "missions", "baseline_captured_at", "TEXT");
            EnsureColumnExists(conn, "missions", "max_concurrency", "INTEGER NOT NULL DEFAULT 1");
            EnsureColumnExists(conn, "missions", "max_dispatch_turns", "INTEGER");
            EnsureColumnExists(conn, "missions", "max_elapsed_seconds", "INTEGER");
            EnsureColumnExists(conn, "turns", "input_tokens", "INTEGER");
            EnsureColumnExists(conn, "turns", "output_tokens", "INTEGER");
            EnsureColumnExists(conn, "turns", "cache_read_tokens", "INTEGER");
            EnsureColumnExists(conn, "turns", "cache_write_tokens", "INTEGER");
            EnsureColumnExists(conn, "turns", "cost_usd", "REAL");
            EnsureColumnExists(conn, "turns", "model", "TEXT");
            EnsureColumnExists(conn, "turns", "context_used_tokens", "INTEGER");
            EnsureColumnExists(conn, "turns", "context_window_tokens", "INTEGER");
            EnsureColumnExists(conn, "turns", "models_json", "TEXT");
        }
    }

    private static void EnsureColumnExists(SqliteConnection conn, string table, string column, string definition)
    {
        using SqliteCommand check = conn.CreateCommand();
        check.CommandText = $"PRAGMA table_info({table});";
        using SqliteDataReader reader = check.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return;
        }
        reader.Close();

        using SqliteCommand alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
        alter.ExecuteNonQuery();
    }
    /// <summary>
    /// Reads a JSON metadata value by key, returning null when it is absent.
    /// </summary>
    public string? GetMetadata(string key)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM metadata WHERE key = $key;";
            cmd.Parameters.AddWithValue("$key", key);
            return cmd.ExecuteScalar() as string;
        }
    }
    /// <summary>
    /// Inserts or replaces one JSON metadata value by key.
    /// </summary>
    public void SetMetadata(string key, string value)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO metadata (key, value) VALUES ($key, $value)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """;
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$value", value);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Creates a mission once per optional caller-supplied request ID.</summary>
    public MissionDto CreateMission(string workspacePath, string goal, string mode = "Auto", string? requestId = null, int maxConcurrency = 1, int? maxDispatchTurns = null, int? maxElapsedSeconds = null)
    {
        if (string.IsNullOrWhiteSpace(workspacePath)) throw new ArgumentException("Workspace path is required.", nameof(workspacePath));
        if (string.IsNullOrWhiteSpace(goal)) throw new ArgumentException("Mission goal is required.", nameof(goal));
        if (maxConcurrency is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(maxConcurrency), "Mission concurrency must be between 1 and 4.");
        if (maxDispatchTurns is <= 0) throw new ArgumentOutOfRangeException(nameof(maxDispatchTurns));
        if (maxElapsedSeconds is <= 0) throw new ArgumentOutOfRangeException(nameof(maxElapsedSeconds));
        string fullPath = Path.GetFullPath(workspacePath);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            if (!string.IsNullOrWhiteSpace(requestId))
            {
                using SqliteCommand find = conn.CreateCommand();
                find.CommandText = "SELECT id FROM missions WHERE request_id = $requestId;";
                find.Parameters.AddWithValue("$requestId", requestId.Trim());
                if (find.ExecuteScalar() is string existingId) return GetMissionCore(conn, existingId)!;
            }
            string id = Guid.NewGuid().ToString("N");
            using SqliteCommand insert = conn.CreateCommand();
            insert.CommandText = "INSERT INTO missions(id, request_id, workspace_path, goal, status, mode, created_at, updated_at, max_concurrency,max_dispatch_turns,max_elapsed_seconds) VALUES($id,$requestId,$path,$goal,'Draft',$mode,$now,$now,$concurrency,$turns,$seconds);";
            insert.Parameters.AddWithValue("$id", id);
            insert.Parameters.AddWithValue("$requestId", (object?)requestId?.Trim() ?? DBNull.Value);
            insert.Parameters.AddWithValue("$path", fullPath);
            insert.Parameters.AddWithValue("$goal", goal.Trim());
            insert.Parameters.AddWithValue("$mode", string.IsNullOrWhiteSpace(mode) ? "Auto" : mode.Trim());
            insert.Parameters.AddWithValue("$concurrency", maxConcurrency);
            insert.Parameters.AddWithValue("$turns", (object?)maxDispatchTurns ?? DBNull.Value);
            insert.Parameters.AddWithValue("$seconds", (object?)maxElapsedSeconds ?? DBNull.Value);
            insert.Parameters.AddWithValue("$now", now.ToString("O"));
            insert.ExecuteNonQuery();
            return GetMissionCore(conn, id)!;
        }
    }

    /// <summary>Creates a mission linked to an existing session and one pending task.</summary>
    public MissionDto WrapSessionInMission(string sessionId, string workspacePath, string goal, string mode = "Auto")
    {
        if (string.IsNullOrWhiteSpace(sessionId)) throw new ArgumentException("Source session ID is required.", nameof(sessionId));
        if (string.IsNullOrWhiteSpace(workspacePath)) throw new ArgumentException("Workspace path is required.", nameof(workspacePath));
        if (string.IsNullOrWhiteSpace(goal)) throw new ArgumentException("Mission goal is required.", nameof(goal));
        string fullPath = Path.GetFullPath(workspacePath);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string missionId = Guid.NewGuid().ToString("N");
        string taskId = Guid.NewGuid().ToString("N");
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteTransaction tx = conn.BeginTransaction();
            using (SqliteCommand session = conn.CreateCommand())
            {
                session.Transaction = tx;
                session.CommandText = "SELECT 1 FROM sessions WHERE id=$id;";
                session.Parameters.AddWithValue("$id", sessionId);
                if (session.ExecuteScalar() is null) throw new InvalidOperationException("Source session was not found.");
            }
            using (SqliteCommand mission = conn.CreateCommand())
            {
                mission.Transaction = tx;
                mission.CommandText = "INSERT INTO missions(id,request_id,workspace_path,goal,status,mode,created_at,updated_at,source_session_id) VALUES($id,NULL,$path,$goal,'Draft',$mode,$now,$now,$session);";
                mission.Parameters.AddWithValue("$id", missionId);
                mission.Parameters.AddWithValue("$path", fullPath);
                mission.Parameters.AddWithValue("$goal", goal.Trim());
                mission.Parameters.AddWithValue("$mode", string.IsNullOrWhiteSpace(mode) ? "Auto" : mode.Trim());
                mission.Parameters.AddWithValue("$now", now.ToString("O"));
                mission.Parameters.AddWithValue("$session", sessionId);
                mission.ExecuteNonQuery();
            }
            using (SqliteCommand task = conn.CreateCommand())
            {
                task.Transaction = tx;
                task.CommandText = "INSERT INTO mission_tasks(id,mission_id,name,role,status,depends_on_json,write_scope_json,required_checks_json) VALUES($id,$mission,$name,'worker','Pending','[]','[]','[]');";
                task.Parameters.AddWithValue("$id", taskId);
                task.Parameters.AddWithValue("$mission", missionId);
                task.Parameters.AddWithValue("$name", goal.Trim());
                task.ExecuteNonQuery();
            }
            tx.Commit();
            return GetMissionCore(conn, missionId)!;
        }
    }

    public MissionDto? GetMission(string id)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            return GetMissionCore(conn, id);
        }
    }

    /// <summary>Appends an event to a mission's durable, per-mission sequence.</summary>
    public MissionEventDto AppendMissionEvent(string missionId, string kind, string status, string message, string? taskId = null, DateTimeOffset? createdAt = null)
    {
        if (string.IsNullOrWhiteSpace(kind)) throw new ArgumentException("Event kind is required.", nameof(kind));
        if (string.IsNullOrWhiteSpace(status)) throw new ArgumentException("Event status is required.", nameof(status));
        if (message is null) throw new ArgumentNullException(nameof(message));
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteTransaction tx = conn.BeginTransaction();
            DateTimeOffset timestamp = createdAt ?? DateTimeOffset.UtcNow;
            MissionEventDto result = InsertMissionEvent(conn, tx, missionId, kind, status, message, taskId, timestamp);
            tx.Commit();
            return result;
        }
    }

    private static MissionEventDto InsertMissionEvent(SqliteConnection conn, SqliteTransaction tx, string missionId, string kind, string status, string message, string? taskId, DateTimeOffset timestamp)
    {
        using SqliteCommand next = conn.CreateCommand(); next.Transaction = tx;
        next.CommandText = "SELECT COALESCE(MAX(sequence),0)+1 FROM mission_events WHERE mission_id=$mission;";
        next.Parameters.AddWithValue("$mission", missionId);
        long sequence = Convert.ToInt64(next.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        using SqliteCommand insert = conn.CreateCommand(); insert.Transaction = tx;
        insert.CommandText = "INSERT INTO mission_events(mission_id,sequence,kind,status,message,task_id,created_at) VALUES($mission,$sequence,$kind,$status,$message,$task,$created);";
        insert.Parameters.AddWithValue("$mission", missionId);
        insert.Parameters.AddWithValue("$sequence", sequence);
        insert.Parameters.AddWithValue("$kind", kind);
        insert.Parameters.AddWithValue("$status", status);
        insert.Parameters.AddWithValue("$message", message);
        insert.Parameters.AddWithValue("$task", (object?)taskId ?? DBNull.Value);
        insert.Parameters.AddWithValue("$created", timestamp.ToString("O"));
        insert.ExecuteNonQuery();
        return new(sequence, kind, status, message, timestamp, taskId);
    }

    /// <summary>Lists a mission's events in append order.</summary>
    public IReadOnlyList<MissionEventDto> ListMissionEvents(string missionId)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT sequence,kind,status,message,created_at,task_id FROM mission_events WHERE mission_id=$mission ORDER BY sequence;";
            cmd.Parameters.AddWithValue("$mission", missionId);
            using SqliteDataReader reader = cmd.ExecuteReader();
            List<MissionEventDto> events = [];
            while (reader.Read()) events.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                DateTimeOffset.Parse(reader.GetString(4)), reader.IsDBNull(5) ? null : reader.GetString(5)));
            return events;
        }
    }

    /// <summary>Returns durable events after a cursor and signals when the caller must reload a snapshot.</summary>
    public MissionEventBatchDto GetMissionEventsAfter(string missionId, long afterSequence)
    {
        if (string.IsNullOrWhiteSpace(missionId)) throw new ArgumentException("Mission ID is required.", nameof(missionId));
        if (afterSequence < 0) throw new ArgumentOutOfRangeException(nameof(afterSequence));
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand bounds = conn.CreateCommand();
            bounds.CommandText = "SELECT COALESCE(MIN(sequence),0),COALESCE(MAX(sequence),0) FROM mission_events WHERE mission_id=$mission;";
            bounds.Parameters.AddWithValue("$mission", missionId);
            using SqliteDataReader boundsReader = bounds.ExecuteReader();
            boundsReader.Read();
            long firstSequence = boundsReader.GetInt64(0);
            long latestSequence = boundsReader.GetInt64(1);
            boundsReader.Close();

            bool requiresSnapshot = afterSequence > latestSequence ||
                (firstSequence > 0 && afterSequence < firstSequence - 1);
            List<MissionEventDto> events = [];
            if (!requiresSnapshot)
            {
                using SqliteCommand cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT sequence,kind,status,message,created_at,task_id FROM mission_events WHERE mission_id=$mission AND sequence>$after ORDER BY sequence;";
                cmd.Parameters.AddWithValue("$mission", missionId);
                cmd.Parameters.AddWithValue("$after", afterSequence);
                using SqliteDataReader reader = cmd.ExecuteReader();
                while (reader.Read()) events.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    DateTimeOffset.Parse(reader.GetString(4)), reader.IsDBNull(5) ? null : reader.GetString(5)));
            }
            return new(events, latestSequence, requiresSnapshot);
        }
    }

    /// <summary>Persists one sanitized check result for a mission candidate.</summary>
    public MissionVerificationCheckDto AddMissionVerificationCheck(AddMissionVerificationCheckRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.MissionId)) throw new ArgumentException("Mission ID is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.CandidateId)) throw new ArgumentException("Candidate ID is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Command)) throw new ArgumentException("Check command is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.WorkingDirectory)) throw new ArgumentException("Working directory is required.", nameof(request));
        string[] allowedStatuses = ["Passed", "Failed", "Skipped", "Unrun"];
        string? status = allowedStatuses.FirstOrDefault(value => value.Equals(request.Status?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (status is null) throw new ArgumentException("Verification status must be Passed, Failed, Skipped, or Unrun.", nameof(request));
        if (request.StartedAt is not null && request.CompletedAt is not null && request.CompletedAt < request.StartedAt)
            throw new ArgumentException("Verification completion time cannot precede its start time.", nameof(request));

        MissionVerificationCheckDto check = new(
            Guid.NewGuid().ToString("N"),
            request.MissionId.Trim(),
            request.CandidateId.Trim(),
            request.Command.Trim(),
            Path.GetFullPath(request.WorkingDirectory.Trim()),
            status,
            request.ExitCode,
            request.StartedAt,
            request.CompletedAt,
            DateTimeOffset.UtcNow,
            request.SanitizedOutput);

        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand insert = conn.CreateCommand();
            insert.CommandText = "INSERT INTO mission_verification_checks(id,mission_id,candidate_id,command,working_directory,status,exit_code,started_at,completed_at,recorded_at,sanitized_output) VALUES($id,$mission,$candidate,$command,$directory,$status,$exit,$started,$completed,$recorded,$output);";
            insert.Parameters.AddWithValue("$id", check.Id);
            insert.Parameters.AddWithValue("$mission", check.MissionId);
            insert.Parameters.AddWithValue("$candidate", check.CandidateId);
            insert.Parameters.AddWithValue("$command", check.Command);
            insert.Parameters.AddWithValue("$directory", check.WorkingDirectory);
            insert.Parameters.AddWithValue("$status", check.Status);
            insert.Parameters.AddWithValue("$exit", (object?)check.ExitCode ?? DBNull.Value);
            insert.Parameters.AddWithValue("$started", (object?)check.StartedAt?.ToString("O") ?? DBNull.Value);
            insert.Parameters.AddWithValue("$completed", (object?)check.CompletedAt?.ToString("O") ?? DBNull.Value);
            insert.Parameters.AddWithValue("$recorded", check.RecordedAt.ToString("O"));
            insert.Parameters.AddWithValue("$output", (object?)check.SanitizedOutput ?? DBNull.Value);
            insert.ExecuteNonQuery();
        }

        return check;
    }

    /// <summary>Loads verification checks in record order, optionally limited to one candidate.</summary>
    public IReadOnlyList<MissionVerificationCheckDto> ListMissionVerificationChecks(string missionId, string? candidateId = null)
    {
        if (string.IsNullOrWhiteSpace(missionId)) throw new ArgumentException("Mission ID is required.", nameof(missionId));
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id,mission_id,candidate_id,command,working_directory,status,exit_code,started_at,completed_at,recorded_at,sanitized_output FROM mission_verification_checks WHERE mission_id=$mission AND ($candidate IS NULL OR candidate_id=$candidate) ORDER BY recorded_at,id;";
            cmd.Parameters.AddWithValue("$mission", missionId.Trim());
            cmd.Parameters.AddWithValue("$candidate", (object?)candidateId?.Trim() ?? DBNull.Value);
            using SqliteDataReader reader = cmd.ExecuteReader();
            List<MissionVerificationCheckDto> checks = [];
            while (reader.Read())
            {
                checks.Add(new MissionVerificationCheckDto(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetInt32(6),
                    reader.IsDBNull(7) ? null : DateTimeOffset.Parse(reader.GetString(7)),
                    reader.IsDBNull(8) ? null : DateTimeOffset.Parse(reader.GetString(8)),
                    DateTimeOffset.Parse(reader.GetString(9)),
                    reader.IsDBNull(10) ? null : reader.GetString(10)));
            }
            return checks;
        }
    }

    public IReadOnlyList<MissionReviewFindingDto> ListMissionReviewFindings(string missionId, string candidateId)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id,path,line,severity,message,created_at FROM mission_review_findings WHERE mission_id=$mission AND candidate_id=$candidate ORDER BY path,line,created_at,id;";
            cmd.Parameters.AddWithValue("$mission", missionId); cmd.Parameters.AddWithValue("$candidate", candidateId);
            using SqliteDataReader reader = cmd.ExecuteReader();
            List<MissionReviewFindingDto> findings = [];
            while (reader.Read()) findings.Add(new(reader.GetString(0), missionId, candidateId, reader.GetString(1),
                reader.GetInt32(2), reader.GetString(3), reader.GetString(4), DateTimeOffset.Parse(reader.GetString(5))));
            return findings;
        }
    }

    public MissionReviewFindingDto AddMissionReviewFinding(AddMissionReviewFindingRequest request)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteTransaction tx = conn.BeginTransaction();
            using SqliteCommand count = conn.CreateCommand(); count.Transaction = tx;
            count.CommandText = "SELECT COUNT(*) FROM mission_review_findings WHERE mission_id=$mission AND candidate_id=$candidate;";
            count.Parameters.AddWithValue("$mission", request.MissionId); count.Parameters.AddWithValue("$candidate", request.CandidateId);
            if (Convert.ToInt32(count.ExecuteScalar()) >= 500) throw new InvalidOperationException("This candidate has reached the 500 finding limit.");
            MissionReviewFindingDto finding = new(Guid.NewGuid().ToString("N"), request.MissionId, request.CandidateId,
                request.Path, request.Line, request.Severity, request.Message, DateTimeOffset.UtcNow);
            using SqliteCommand insert = conn.CreateCommand(); insert.Transaction = tx;
            insert.CommandText = "INSERT INTO mission_review_findings(id,mission_id,candidate_id,path,line,severity,message,created_at) VALUES($id,$mission,$candidate,$path,$line,$severity,$message,$created);";
            insert.Parameters.AddWithValue("$id", finding.Id); insert.Parameters.AddWithValue("$mission", finding.MissionId);
            insert.Parameters.AddWithValue("$candidate", finding.CandidateId); insert.Parameters.AddWithValue("$path", finding.Path);
            insert.Parameters.AddWithValue("$line", finding.Line); insert.Parameters.AddWithValue("$severity", finding.Severity);
            insert.Parameters.AddWithValue("$message", finding.Message); insert.Parameters.AddWithValue("$created", finding.CreatedAt.ToString("O"));
            insert.ExecuteNonQuery(); tx.Commit();
            return finding;
        }
    }

    public bool RemoveMissionReviewFinding(RemoveMissionReviewFindingRequest request)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM mission_review_findings WHERE id=$id AND mission_id=$mission AND candidate_id=$candidate;";
            cmd.Parameters.AddWithValue("$id", request.FindingId); cmd.Parameters.AddWithValue("$mission", request.MissionId);
            cmd.Parameters.AddWithValue("$candidate", request.CandidateId);
            return cmd.ExecuteNonQuery() == 1;
        }
    }

    public void ApplyMissionPlan(ApplyMissionPlanRequest request)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            MissionDto mission = GetMissionCore(conn, request.MissionId)
                ?? throw new InvalidOperationException("Mission was not found.");
            if (mission.Sequence != request.ExpectedSequence)
                throw new InvalidOperationException("The mission changed. Validate the plan again.");
            if (mission.Tasks.Any(t => t.Status == "Running"))
                throw new InvalidOperationException("Wait for running tasks before applying a plan.");
            MissionPlanValidation validation = MissionPlanValidator.Validate(request.Proposal, mission);
            if (!validation.IsValid) throw new InvalidOperationException(string.Join(" ", validation.Errors));
            if (request.Proposal.Tasks.Any(t => t.Permissions.Count > 0))
                throw new InvalidOperationException("Scoped permissions cannot be enforced by this runtime. Remove requested permissions before applying.");
            if (validation.RequiresExpansionApproval && !request.ApproveScopeExpansion)
                throw new InvalidOperationException("Write scope expansion requires explicit approval.");

            Dictionary<string, ProposedMissionTask> drafts = request.Proposal.Tasks.ToDictionary(t => t.Id, StringComparer.Ordinal);
            Dictionary<string, MissionTaskDto> previous = mission.Tasks.ToDictionary(t => t.Id, StringComparer.Ordinal);
            foreach (MissionTaskDto task in mission.Tasks.Where(t => t.Status == "Completed" || t.Attempts.Count > 0))
            {
                if (!drafts.TryGetValue(task.Id, out ProposedMissionTask? draft) ||
                    task.Name != draft.Name || task.Role != draft.Role ||
                    !task.DependsOn.SequenceEqual(draft.DependsOn) ||
                    !task.WriteScope.SequenceEqual(draft.WriteScope) ||
                    !task.RequiredChecks.SequenceEqual(draft.RequiredChecks) ||
                    (task.EstimatedMinutes.HasValue && task.EstimatedMinutes != draft.EstimatedMinutes))
                    throw new InvalidOperationException($"Task '{task.Id}' has execution history and must be preserved.");
            }

            Dictionary<string, string> ids = request.Proposal.Tasks.ToDictionary(t => t.Id,
                t => previous.ContainsKey(t.Id) ? t.Id : Guid.NewGuid().ToString("N"), StringComparer.Ordinal);
            using SqliteTransaction tx = conn.BeginTransaction();
            using (SqliteCommand update = conn.CreateCommand())
            {
                update.Transaction = tx;
                update.CommandText = "UPDATE missions SET status=CASE WHEN status='Paused' THEN status ELSE 'Pending' END,updated_at=$now,sequence=sequence+1 WHERE id=$id AND sequence=$sequence;";
                update.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
                update.Parameters.AddWithValue("$id", mission.Id);
                update.Parameters.AddWithValue("$sequence", request.ExpectedSequence);
                if (update.ExecuteNonQuery() != 1) throw new InvalidOperationException("The mission changed. Validate the plan again.");
            }
            foreach (MissionTaskDto task in mission.Tasks.Where(t => !drafts.ContainsKey(t.Id)))
            {
                using SqliteCommand delete = conn.CreateCommand(); delete.Transaction = tx;
                delete.CommandText = "DELETE FROM mission_tasks WHERE id=$id AND mission_id=$mission;";
                delete.Parameters.AddWithValue("$id", task.Id); delete.Parameters.AddWithValue("$mission", mission.Id);
                delete.ExecuteNonQuery();
            }
            foreach (ProposedMissionTask task in request.Proposal.Tasks)
            {
                using SqliteCommand write = conn.CreateCommand(); write.Transaction = tx;
                write.CommandText = previous.ContainsKey(task.Id)
                    ? "UPDATE mission_tasks SET name=$name,role=$role,depends_on_json=$deps,write_scope_json=$scope,required_checks_json=$checks WHERE id=$id AND mission_id=$mission;"
                    : "INSERT INTO mission_tasks(id,mission_id,name,role,status,depends_on_json,write_scope_json,required_checks_json) VALUES($id,$mission,$name,$role,'Pending',$deps,$scope,$checks);";
                write.Parameters.AddWithValue("$id", ids[task.Id]); write.Parameters.AddWithValue("$mission", mission.Id);
                write.Parameters.AddWithValue("$name", task.Name); write.Parameters.AddWithValue("$role", task.Role);
                write.Parameters.AddWithValue("$deps", JsonSerializer.Serialize(task.DependsOn.Select(id => ids[id])));
                write.Parameters.AddWithValue("$scope", JsonSerializer.Serialize(task.WriteScope));
                write.Parameters.AddWithValue("$checks", JsonSerializer.Serialize(task.RequiredChecks));
                write.ExecuteNonQuery();
                using SqliteCommand estimate = conn.CreateCommand(); estimate.Transaction = tx;
                estimate.CommandText = "INSERT INTO mission_task_estimates(task_id,estimated_minutes) VALUES($id,$minutes) ON CONFLICT(task_id) DO UPDATE SET estimated_minutes=excluded.estimated_minutes;";
                estimate.Parameters.AddWithValue("$id", ids[task.Id]); estimate.Parameters.AddWithValue("$minutes", task.EstimatedMinutes);
                estimate.ExecuteNonQuery();
            }
            InsertMissionEvent(conn, tx, mission.Id, "PlanApplied", "Pending",
                request.ApproveScopeExpansion ? "Plan applied with explicit scope approval." : "Plan applied.", null, DateTimeOffset.UtcNow);
            tx.Commit();
        }
    }

    public MissionTaskDto AddMissionTask(AddMissionTaskRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Role)) throw new ArgumentException("Task name and role are required.");
        string id = string.IsNullOrWhiteSpace(request.TaskId) ? Guid.NewGuid().ToString("N") : request.TaskId.Trim();
        string[] dependencies = request.DependsOn?.Distinct(StringComparer.Ordinal).ToArray() ?? [];
        if (dependencies.Contains(id, StringComparer.Ordinal)) throw new ArgumentException("A task cannot depend on itself.");
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteTransaction tx = conn.BeginTransaction();
            using SqliteCommand exists = conn.CreateCommand(); exists.Transaction = tx;
            exists.CommandText = "SELECT 1 FROM missions WHERE id=$id;"; exists.Parameters.AddWithValue("$id", request.MissionId);
            if (exists.ExecuteScalar() is null) throw new InvalidOperationException("Mission was not found.");
            List<MissionTaskDto> candidateTasks = [];
            using (SqliteCommand readTasks = conn.CreateCommand())
            {
                readTasks.Transaction = tx;
                readTasks.CommandText = "SELECT id,name,role,status,depends_on_json,write_scope_json,required_checks_json,summary FROM mission_tasks WHERE mission_id=$mission;";
                readTasks.Parameters.AddWithValue("$mission", request.MissionId);
                using SqliteDataReader taskReader = readTasks.ExecuteReader();
                while (taskReader.Read())
                    candidateTasks.Add(new(taskReader.GetString(0), request.MissionId, taskReader.GetString(1), taskReader.GetString(2), taskReader.GetString(3),
                        JsonSerializer.Deserialize<string[]>(taskReader.GetString(4)) ?? [], JsonSerializer.Deserialize<string[]>(taskReader.GetString(5)) ?? [],
                        JsonSerializer.Deserialize<string[]>(taskReader.GetString(6)) ?? [], [], taskReader.IsDBNull(7) ? null : taskReader.GetString(7)));
            }
            candidateTasks.Add(new(id, request.MissionId, request.Name.Trim(), request.Role.Trim(), "Pending", dependencies, request.WriteScope ?? [], request.RequiredChecks ?? [], []));
            MissionTaskGraph.Validate(candidateTasks);
            using SqliteCommand insert = conn.CreateCommand(); insert.Transaction = tx;
            insert.CommandText = "INSERT INTO mission_tasks(id,mission_id,name,role,status,depends_on_json,write_scope_json,required_checks_json) VALUES($id,$mission,$name,$role,'Pending',$deps,$scope,$checks);";
            insert.Parameters.AddWithValue("$id", id); insert.Parameters.AddWithValue("$mission", request.MissionId); insert.Parameters.AddWithValue("$name", request.Name.Trim()); insert.Parameters.AddWithValue("$role", request.Role.Trim());
            insert.Parameters.AddWithValue("$deps", JsonSerializer.Serialize(dependencies)); insert.Parameters.AddWithValue("$scope", JsonSerializer.Serialize(request.WriteScope ?? [])); insert.Parameters.AddWithValue("$checks", JsonSerializer.Serialize(request.RequiredChecks ?? [])); insert.ExecuteNonQuery();
            using (SqliteCommand missionUpdate = conn.CreateCommand())
            {
                missionUpdate.Transaction = tx;
                missionUpdate.CommandText = "UPDATE missions SET status=CASE WHEN status IN ('Paused','Running') THEN status ELSE 'Pending' END,updated_at=$now,sequence=sequence+1 WHERE id=$mission;";
                missionUpdate.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O")); missionUpdate.Parameters.AddWithValue("$mission", request.MissionId); missionUpdate.ExecuteNonQuery();
            }
            tx.Commit();
            return new MissionTaskDto(id, request.MissionId, request.Name.Trim(), request.Role.Trim(), "Pending", dependencies, request.WriteScope ?? [], request.RequiredChecks ?? [], []);
        }
    }

    public MissionAttemptDto StartMissionAttempt(string missionId, string taskId, string provider, string? sessionId, string? turnId, string? worktreePath)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            MissionDto missionSnapshot = GetMissionCore(conn, missionId)
                ?? throw new InvalidOperationException("Mission was not found.");
            MissionTaskDto taskSnapshot = missionSnapshot.Tasks.FirstOrDefault(task => task.Id == taskId)
                ?? throw new InvalidOperationException("Mission task was not found.");
            MissionTaskDto[] runningTasks = missionSnapshot.Tasks.Where(task => task.Status == "Running").ToArray();
            if (runningTasks.Length >= missionSnapshot.MaxConcurrency)
                throw new InvalidOperationException($"Mission concurrency limit of {missionSnapshot.MaxConcurrency} is already in use.");
            if (missionSnapshot.Status == "Paused")
                throw new InvalidOperationException("Resume the mission before starting a task.");
            if (MissionDispatchBudget.GetExhaustion(missionSnapshot, DateTimeOffset.UtcNow) is string budgetReason)
                throw new InvalidOperationException(budgetReason);
            if (taskSnapshot.Status == "Failed" && MissionFailurePolicy.EvaluateRepair(taskSnapshot.Attempts) is { Allowed: false } repair)
                throw new InvalidOperationException(repair.Reason);
            if (runningTasks.Any(running => !MissionTaskGraph.AreWriteScopesDisjoint(taskSnapshot, running)))
                throw new InvalidOperationException("Concurrent tasks need explicit, disjoint write scopes.");
            using SqliteTransaction tx = conn.BeginTransaction();
            using SqliteCommand numberCommand = conn.CreateCommand(); numberCommand.Transaction = tx;
            numberCommand.CommandText = "SELECT COALESCE(MAX(a.number),0)+1 FROM mission_attempts a JOIN mission_tasks t ON t.id=a.task_id WHERE t.mission_id=$mission AND t.id=$task;";
            numberCommand.Parameters.AddWithValue("$mission", missionId); numberCommand.Parameters.AddWithValue("$task", taskId);
            int number = Convert.ToInt32(numberCommand.ExecuteScalar());
            using SqliteCommand updateTask = conn.CreateCommand(); updateTask.Transaction = tx;
            updateTask.CommandText = "UPDATE mission_tasks SET status='Running' WHERE id=$task AND mission_id=$mission AND status IN ('Pending','Failed','Cancelled');";
            updateTask.Parameters.AddWithValue("$task", taskId); updateTask.Parameters.AddWithValue("$mission", missionId);
            if (updateTask.ExecuteNonQuery() != 1) throw new InvalidOperationException("Mission task is missing or cannot be started from its current state.");
            string id = Guid.NewGuid().ToString("N"); DateTimeOffset startedAt = DateTimeOffset.UtcNow;
            using SqliteCommand insert = conn.CreateCommand(); insert.Transaction = tx;
            insert.CommandText = "INSERT INTO mission_attempts(id,task_id,number,provider,status,started_at,session_id,turn_id,worktree_path) VALUES($id,$task,$number,$provider,'Running',$started,$session,$turn,$worktree);";
            insert.Parameters.AddWithValue("$id", id); insert.Parameters.AddWithValue("$task", taskId); insert.Parameters.AddWithValue("$number", number); insert.Parameters.AddWithValue("$provider", provider); insert.Parameters.AddWithValue("$started", startedAt.ToString("O")); insert.Parameters.AddWithValue("$session", (object?)sessionId ?? DBNull.Value); insert.Parameters.AddWithValue("$turn", (object?)turnId ?? DBNull.Value); insert.Parameters.AddWithValue("$worktree", (object?)worktreePath ?? DBNull.Value); insert.ExecuteNonQuery();
            using SqliteCommand mission = conn.CreateCommand(); mission.Transaction = tx;
            mission.CommandText = "UPDATE missions SET status='Running',updated_at=$now,sequence=sequence+1 WHERE id=$mission;";
            mission.Parameters.AddWithValue("$now", startedAt.ToString("O")); mission.Parameters.AddWithValue("$mission", missionId); mission.ExecuteNonQuery();
            tx.Commit();
            return new MissionAttemptDto(id, taskId, number, provider, "Running", startedAt, sessionId, turnId, worktreePath);
        }
    }

    public void CompleteMissionAttempt(string attemptId, string status, string? failure = null)
    {
        if (status is not ("Completed" or "Failed" or "Cancelled")) throw new ArgumentException("Invalid terminal attempt status.", nameof(status));
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteTransaction tx = conn.BeginTransaction();
            using SqliteCommand update = conn.CreateCommand(); update.Transaction = tx;
            update.CommandText = "UPDATE mission_attempts SET status=$status,completed_at=$completed,failure=$failure WHERE id=$id AND status='Running';";
            update.Parameters.AddWithValue("$status", status); update.Parameters.AddWithValue("$completed", DateTimeOffset.UtcNow.ToString("O")); update.Parameters.AddWithValue("$failure", (object?)failure ?? DBNull.Value); update.Parameters.AddWithValue("$id", attemptId);
            if (update.ExecuteNonQuery() != 1)
            {
                using SqliteCommand existing = conn.CreateCommand(); existing.Transaction = tx;
                existing.CommandText = "SELECT status FROM mission_attempts WHERE id=$id;"; existing.Parameters.AddWithValue("$id", attemptId);
                if (existing.ExecuteScalar() is string prior && prior is "Completed" or "Failed" or "Cancelled") { tx.Commit(); return; }
                throw new InvalidOperationException("Running mission attempt was not found.");
            }
            using SqliteCommand ownership = conn.CreateCommand(); ownership.Transaction = tx;
            ownership.CommandText = "SELECT t.mission_id,t.id FROM mission_attempts a JOIN mission_tasks t ON t.id=a.task_id WHERE a.id=$id;";
            ownership.Parameters.AddWithValue("$id", attemptId);
            using SqliteDataReader ownershipReader = ownership.ExecuteReader();
            if (!ownershipReader.Read()) throw new InvalidOperationException("Mission attempt ownership was not found.");
            string missionId = ownershipReader.GetString(0);
            string taskId = ownershipReader.GetString(1);
            ownershipReader.Close();
            using SqliteCommand task = conn.CreateCommand(); task.Transaction = tx;
            task.CommandText = "UPDATE mission_tasks SET status=$status,summary=$summary WHERE id=(SELECT task_id FROM mission_attempts WHERE id=$id);";
            task.Parameters.AddWithValue("$status", status); task.Parameters.AddWithValue("$summary", (object?)failure ?? DBNull.Value); task.Parameters.AddWithValue("$id", attemptId); task.ExecuteNonQuery();
            using SqliteCommand mission = conn.CreateCommand(); mission.Transaction = tx;
            mission.CommandText = "UPDATE missions SET status=CASE WHEN missions.status='Paused' THEN 'Paused' WHEN EXISTS (SELECT 1 FROM mission_tasks t WHERE t.mission_id=missions.id AND t.status='Running') THEN 'Running' WHEN EXISTS (SELECT 1 FROM mission_tasks t WHERE t.mission_id=missions.id AND t.status='Failed') THEN 'Failed' WHEN EXISTS (SELECT 1 FROM mission_tasks t WHERE t.mission_id=missions.id AND t.status='Cancelled') THEN 'Cancelled' WHEN EXISTS (SELECT 1 FROM mission_tasks t WHERE t.mission_id=missions.id AND t.status='Pending') THEN 'Running' ELSE 'Completed' END,updated_at=$now,sequence=sequence+1 WHERE id=(SELECT t.mission_id FROM mission_attempts a JOIN mission_tasks t ON t.id=a.task_id WHERE a.id=$id);";
            mission.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O")); mission.Parameters.AddWithValue("$id", attemptId); mission.ExecuteNonQuery();
            string eventKind = status switch { "Completed" => "TaskCompleted", "Cancelled" => "TaskCancelled", _ => "TaskFailed" };
            string eventMessage = status == "Completed" ? "Task completed." : failure ?? (status == "Cancelled" ? "Cancelled by user." : "Task failed.");
            InsertMissionEvent(conn, tx, missionId, eventKind, status, eventMessage, taskId, DateTimeOffset.UtcNow);
            tx.Commit();
        }
    }

    public void AttachMissionAttempt(string attemptId, string sessionId, string turnId)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE mission_attempts SET session_id=$session,turn_id=$turn WHERE id=$id AND status='Running';";
            cmd.Parameters.AddWithValue("$session", sessionId); cmd.Parameters.AddWithValue("$turn", turnId); cmd.Parameters.AddWithValue("$id", attemptId);
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("Running mission attempt was not found.");
        }
    }

    public void SetMissionAttemptWorktree(string attemptId, string worktreePath)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE mission_attempts SET worktree_path=$path WHERE id=$id AND status='Running';";
            cmd.Parameters.AddWithValue("$path", worktreePath); cmd.Parameters.AddWithValue("$id", attemptId);
            if (cmd.ExecuteNonQuery() != 1) throw new InvalidOperationException("Running mission attempt was not found.");
        }
    }

    /// <summary>Atomically replaces the changed-file manifest for a mission attempt.</summary>
    public void SetMissionAttemptChangedFiles(string attemptId, IReadOnlyList<MissionAttemptFileDto> files)
    {
        if (string.IsNullOrWhiteSpace(attemptId)) throw new ArgumentException("Attempt ID is required.", nameof(attemptId));
        ArgumentNullException.ThrowIfNull(files);

        MissionAttemptFileDto[] normalized = files.Select(file =>
        {
            if (file is null) throw new ArgumentException("Changed-file manifest entries cannot be null.", nameof(files));
            string path = file.Path?.Trim().Replace('\\', '/') ?? string.Empty;
            if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || (path.Length >= 2 && char.IsAsciiLetter(path[0]) && path[1] == ':') || path.Split('/').Any(segment => segment == ".."))
                throw new ArgumentException("Changed-file paths must be non-empty workspace-relative paths.", nameof(files));
            if (string.IsNullOrWhiteSpace(file.Status)) throw new ArgumentException("Changed-file status is required.", nameof(files));
            if (file.Additions < 0 || file.Deletions < 0) throw new ArgumentException("Changed-file line counts cannot be negative.", nameof(files));
            return file with { Path = path, Status = file.Status.Trim() };
        }).ToArray();
        if (normalized.Select(file => file.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != normalized.Length)
            throw new ArgumentException("Changed-file manifest paths must be unique.", nameof(files));

        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteTransaction tx = conn.BeginTransaction();
            using SqliteCommand exists = conn.CreateCommand(); exists.Transaction = tx;
            exists.CommandText = "SELECT 1 FROM mission_attempts WHERE id=$id;";
            exists.Parameters.AddWithValue("$id", attemptId.Trim());
            if (exists.ExecuteScalar() is null) throw new InvalidOperationException("Mission attempt was not found.");

            using SqliteCommand delete = conn.CreateCommand(); delete.Transaction = tx;
            delete.CommandText = "DELETE FROM mission_attempt_files WHERE attempt_id=$id;";
            delete.Parameters.AddWithValue("$id", attemptId.Trim());
            delete.ExecuteNonQuery();

            foreach (MissionAttemptFileDto file in normalized)
            {
                using SqliteCommand insert = conn.CreateCommand(); insert.Transaction = tx;
                insert.CommandText = "INSERT INTO mission_attempt_files(attempt_id,path,status,additions,deletions) VALUES($attempt,$path,$status,$additions,$deletions);";
                insert.Parameters.AddWithValue("$attempt", attemptId.Trim());
                insert.Parameters.AddWithValue("$path", file.Path);
                insert.Parameters.AddWithValue("$status", file.Status);
                insert.Parameters.AddWithValue("$additions", (object?)file.Additions ?? DBNull.Value);
                insert.Parameters.AddWithValue("$deletions", (object?)file.Deletions ?? DBNull.Value);
                insert.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public MissionDto SetMissionStatus(string missionId, string status, IReadOnlyList<string> allowedCurrentStatuses)
    {
        if (status is not ("Running" or "Paused" or "Pending")) throw new ArgumentException("Invalid mission status transition.", nameof(status));
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteTransaction tx = conn.BeginTransaction();
            using SqliteCommand update = conn.CreateCommand(); update.Transaction = tx;
            string[] allowed = allowedCurrentStatuses.Distinct(StringComparer.Ordinal).ToArray();
            if (allowed.Length == 0) throw new ArgumentException("At least one current status is required.", nameof(allowedCurrentStatuses));
            string[] paramNames = allowed.Select((_, index) => "$status" + index).ToArray();
            update.CommandText = $"UPDATE missions SET status=$next,updated_at=$now,sequence=sequence+1 WHERE id=$id AND status IN ({string.Join(",", paramNames)});";
            update.Parameters.AddWithValue("$next", status); update.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O")); update.Parameters.AddWithValue("$id", missionId);
            for (int i = 0; i < allowed.Length; i++) update.Parameters.AddWithValue(paramNames[i], allowed[i]);
            if (update.ExecuteNonQuery() != 1) throw new InvalidOperationException("Mission was not found or cannot transition from its current status.");
            tx.Commit();
            return GetMissionCore(conn, missionId)!;
        }
    }

    /// <summary>Persists the source revision and workspace edits observed before mission execution.</summary>
    public MissionDto SetMissionBaseline(string missionId, MissionBaselineDto baseline, DateTimeOffset? capturedAt = null)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE missions SET base_commit=$commit, baseline_status_json=$status, baseline_captured_at=$captured WHERE id=$id AND baseline_captured_at IS NULL;";
            cmd.Parameters.AddWithValue("$commit", (object?)baseline.BaseCommit ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$status", JsonSerializer.Serialize(baseline.PreExistingChanges));
            cmd.Parameters.AddWithValue("$captured", (capturedAt ?? DateTimeOffset.UtcNow).ToString("O"));
            cmd.Parameters.AddWithValue("$id", missionId);
            cmd.ExecuteNonQuery();
            return GetMissionCore(conn, missionId) ?? throw new InvalidOperationException("Mission was not found.");
        }
    }

    /// <summary>Persists the current integration candidate, including a recoverable failure state.</summary>
    public void SetMissionIntegrationCandidate(MissionIntegrationCandidateDto candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (string.IsNullOrWhiteSpace(candidate.MissionId) ||
            ((candidate.Status is "Preparing" or "Ready") && string.IsNullOrWhiteSpace(candidate.WorkingDirectory)))
            throw new ArgumentException("Preparing and ready integration candidates need a mission and worktree directory.", nameof(candidate));
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO mission_integration_candidates(mission_id,working_directory,status,created_at,files_json,error) VALUES($mission,$directory,$status,$created,$files,$error) ON CONFLICT(mission_id) DO UPDATE SET working_directory=excluded.working_directory,status=excluded.status,created_at=excluded.created_at,files_json=excluded.files_json,error=excluded.error;";
            cmd.Parameters.AddWithValue("$mission", candidate.MissionId);
            cmd.Parameters.AddWithValue("$directory", (object?)candidate.WorkingDirectory ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$status", candidate.Status);
            cmd.Parameters.AddWithValue("$created", candidate.CreatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$files", JsonSerializer.Serialize(candidate.Files));
            cmd.Parameters.AddWithValue("$error", (object?)candidate.Error ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<MissionDto> ListMissions(string? workspacePath = null)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            if (string.IsNullOrWhiteSpace(workspacePath)) cmd.CommandText = "SELECT id FROM missions ORDER BY updated_at DESC;";
            else
            {
                cmd.CommandText = "SELECT id FROM missions WHERE workspace_path = $path ORDER BY updated_at DESC;";
                cmd.Parameters.AddWithValue("$path", Path.GetFullPath(workspacePath));
            }
            using SqliteDataReader reader = cmd.ExecuteReader();
            List<string> ids = [];
            while (reader.Read()) ids.Add(reader.GetString(0));
            reader.Close();
            return ids.Select(id => GetMissionCore(conn, id)!).ToList();
        }
    }

    private static MissionDto? GetMissionCore(SqliteConnection conn, string id)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id,workspace_path,goal,status,mode,created_at,updated_at,sequence,base_commit,error,source_session_id,baseline_status_json,baseline_captured_at,max_concurrency,max_dispatch_turns,max_elapsed_seconds FROM missions WHERE id=$id;";
        cmd.Parameters.AddWithValue("$id", id);
        using SqliteDataReader reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        MissionDto mission = new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
            DateTimeOffset.Parse(reader.GetString(5)), DateTimeOffset.Parse(reader.GetString(6)), [], reader.GetInt64(7),
            reader.IsDBNull(8) ? null : reader.GetString(8), reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10));
        string? baselineStatusJson = reader.IsDBNull(11) ? null : reader.GetString(11);
        DateTimeOffset? baselineCapturedAt = reader.IsDBNull(12) ? null : DateTimeOffset.Parse(reader.GetString(12));
        int maxConcurrency = reader.GetInt32(13);
        int? maxDispatchTurns = reader.IsDBNull(14) ? null : reader.GetInt32(14);
        int? maxElapsedSeconds = reader.IsDBNull(15) ? null : reader.GetInt32(15);
        reader.Close();
        using SqliteCommand tasks = conn.CreateCommand(); tasks.CommandText = "SELECT id,name,role,status,depends_on_json,write_scope_json,required_checks_json,summary,(SELECT estimated_minutes FROM mission_task_estimates e WHERE e.task_id=mission_tasks.id) FROM mission_tasks WHERE mission_id=$id ORDER BY rowid;"; tasks.Parameters.AddWithValue("$id", id);
        using SqliteDataReader taskReader = tasks.ExecuteReader(); List<MissionTaskDto> taskList = [];
        while (taskReader.Read()) taskList.Add(new MissionTaskDto(taskReader.GetString(0), id, taskReader.GetString(1), taskReader.GetString(2), taskReader.GetString(3), JsonSerializer.Deserialize<string[]>(taskReader.GetString(4)) ?? [], JsonSerializer.Deserialize<string[]>(taskReader.GetString(5)) ?? [], JsonSerializer.Deserialize<string[]>(taskReader.GetString(6)) ?? [], [], taskReader.IsDBNull(7) ? null : taskReader.GetString(7)) { EstimatedMinutes = taskReader.IsDBNull(8) ? null : taskReader.GetInt32(8) });
        taskReader.Close();
        for (int i = 0; i < taskList.Count; i++)
        {
            using SqliteCommand attempts = conn.CreateCommand();
            attempts.CommandText = """
                SELECT a.id,a.number,a.provider,a.status,a.started_at,a.session_id,a.turn_id,a.worktree_path,a.completed_at,a.failure,
                       t.input_tokens,t.output_tokens,t.cache_read_tokens,t.cache_write_tokens,t.cost_usd,
                       t.model,t.context_used_tokens,t.context_window_tokens,t.models_json
                FROM mission_attempts a LEFT JOIN turns t ON t.id=a.turn_id AND t.session_id=a.session_id
                WHERE a.task_id=$task ORDER BY a.number;
                """;
            attempts.Parameters.AddWithValue("$task", taskList[i].Id);
            using SqliteDataReader attemptReader = attempts.ExecuteReader();
            List<MissionAttemptDto> attemptList = [];
            while (attemptReader.Read()) attemptList.Add(new(attemptReader.GetString(0), taskList[i].Id, attemptReader.GetInt32(1), attemptReader.GetString(2), attemptReader.GetString(3),
                DateTimeOffset.Parse(attemptReader.GetString(4)), attemptReader.IsDBNull(5) ? null : attemptReader.GetString(5), attemptReader.IsDBNull(6) ? null : attemptReader.GetString(6),
                attemptReader.IsDBNull(7) ? null : attemptReader.GetString(7), attemptReader.IsDBNull(8) ? null : DateTimeOffset.Parse(attemptReader.GetString(8)), attemptReader.IsDBNull(9) ? null : attemptReader.GetString(9))
                { Usage = ReadUsage(attemptReader, 10) });
            attemptReader.Close();
            for (int attemptIndex = 0; attemptIndex < attemptList.Count; attemptIndex++)
            {
                using SqliteCommand files = conn.CreateCommand();
                files.CommandText = "SELECT path,status,additions,deletions FROM mission_attempt_files WHERE attempt_id=$attempt ORDER BY path COLLATE NOCASE;";
                files.Parameters.AddWithValue("$attempt", attemptList[attemptIndex].Id);
                using SqliteDataReader fileReader = files.ExecuteReader();
                List<MissionAttemptFileDto> changedFiles = [];
                while (fileReader.Read()) changedFiles.Add(new MissionAttemptFileDto(
                    fileReader.GetString(0), fileReader.GetString(1),
                    fileReader.IsDBNull(2) ? null : fileReader.GetInt32(2),
                    fileReader.IsDBNull(3) ? null : fileReader.GetInt32(3)));
                attemptList[attemptIndex] = attemptList[attemptIndex] with { ChangedFiles = changedFiles };
            }
            taskList[i] = taskList[i] with { Attempts = attemptList };
        }
        using SqliteCommand eventCommand = conn.CreateCommand();
        eventCommand.CommandText = "SELECT sequence,kind,status,message,created_at,task_id FROM mission_events WHERE mission_id=$id ORDER BY sequence;";
        eventCommand.Parameters.AddWithValue("$id", id);
        using SqliteDataReader eventReader = eventCommand.ExecuteReader();
        List<MissionEventDto> eventList = [];
        while (eventReader.Read()) eventList.Add(new(eventReader.GetInt64(0), eventReader.GetString(1), eventReader.GetString(2), eventReader.GetString(3),
            DateTimeOffset.Parse(eventReader.GetString(4)), eventReader.IsDBNull(5) ? null : eventReader.GetString(5)));
        eventReader.Close();
        using SqliteCommand checkCommand = conn.CreateCommand();
        checkCommand.CommandText = "SELECT id,mission_id,candidate_id,command,working_directory,status,exit_code,started_at,completed_at,recorded_at,sanitized_output FROM mission_verification_checks WHERE mission_id=$id ORDER BY recorded_at,id;";
        checkCommand.Parameters.AddWithValue("$id", id);
        using SqliteDataReader checkReader = checkCommand.ExecuteReader();
        List<MissionVerificationCheckDto> checks = [];
        while (checkReader.Read())
        {
            checks.Add(new MissionVerificationCheckDto(
                checkReader.GetString(0), checkReader.GetString(1), checkReader.GetString(2), checkReader.GetString(3), checkReader.GetString(4), checkReader.GetString(5),
                checkReader.IsDBNull(6) ? null : checkReader.GetInt32(6), checkReader.IsDBNull(7) ? null : DateTimeOffset.Parse(checkReader.GetString(7)),
                checkReader.IsDBNull(8) ? null : DateTimeOffset.Parse(checkReader.GetString(8)), DateTimeOffset.Parse(checkReader.GetString(9)),
                checkReader.IsDBNull(10) ? null : checkReader.GetString(10)));
        }
        MissionIntegrationCandidateDto? integrationCandidate = null;
        using (SqliteCommand integration = conn.CreateCommand())
        {
            integration.CommandText = "SELECT working_directory,status,created_at,files_json,error FROM mission_integration_candidates WHERE mission_id=$id;";
            integration.Parameters.AddWithValue("$id", id);
            using SqliteDataReader integrationReader = integration.ExecuteReader();
            if (integrationReader.Read()) integrationCandidate = new MissionIntegrationCandidateDto(
                id, integrationReader.IsDBNull(0) ? null : integrationReader.GetString(0), integrationReader.GetString(1), DateTimeOffset.Parse(integrationReader.GetString(2)),
                JsonSerializer.Deserialize<MissionAttemptFileDto[]>(integrationReader.GetString(3)) ?? [],
                integrationReader.IsDBNull(4) ? null : integrationReader.GetString(4));
        }
        MissionDto result = mission with
        {
            Tasks = taskList,
            Events = eventList,
            VerificationChecks = checks,
            BaselineChanges = string.IsNullOrWhiteSpace(baselineStatusJson)
                ? []
                : JsonSerializer.Deserialize<GitFileChangeDto[]>(baselineStatusJson) ?? [],
            BaselineCapturedAt = baselineCapturedAt,
            MaxConcurrency = maxConcurrency,
            MaxDispatchTurns = maxDispatchTurns,
            MaxElapsedSeconds = maxElapsedSeconds,
            IntegrationCandidate = integrationCandidate,
        };
        return result with { PlanFingerprint = MissionExecutionPolicy.Fingerprint(result) };
    }

    /// <summary>
    /// Marks unfinished turns as interrupted and pending decisions as cancelled on startup.
    /// </summary>
    /// <summary>
    /// Marks persisted in-progress turns and pending decisions as interrupted at startup.
    /// Returns counts of rows changed for runtime diagnostics.
    /// </summary>
    public (int InterruptedTurns, int CancelledDecisions) RecoverInterruptedState()
    {
        string now = DateTimeOffset.UtcNow.ToString("O");
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteTransaction tx = conn.BeginTransaction();

            List<(string MissionId, string TaskId, string Status)> recoveredAttempts = [];
            using (SqliteCommand cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT t.mission_id,a.task_id,CASE WHEN a.turn_id IS NOT NULL AND tr.status='completed' THEN 'Completed' ELSE 'Failed' END FROM mission_attempts a JOIN mission_tasks t ON t.id=a.task_id LEFT JOIN turns tr ON tr.id=a.turn_id WHERE a.status='Running';";
                using SqliteDataReader reader = cmd.ExecuteReader();
                while (reader.Read()) recoveredAttempts.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
            }

            List<string> interruptedCandidates = [];
            using (SqliteCommand cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT mission_id FROM mission_integration_candidates WHERE status='Preparing';";
                using SqliteDataReader reader = cmd.ExecuteReader();
                while (reader.Read()) interruptedCandidates.Add(reader.GetString(0));
            }
            using (SqliteCommand cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE mission_integration_candidates SET status='Blocked',error=COALESCE(error,'Runtime restarted while the integration candidate was being assembled. The task outputs remain available. Build a new candidate to retry.') WHERE status='Preparing';";
                cmd.ExecuteNonQuery();
            }

            int turns;
            using (SqliteCommand cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    UPDATE turns
                    SET status = 'interrupted',
                        error = COALESCE(error, 'Runtime restarted before turn completed.'),
                        completed_at = COALESCE(completed_at, $now)
                    WHERE status = 'running';
                    """;
                cmd.Parameters.AddWithValue("$now", now);
                turns = cmd.ExecuteNonQuery();
            }

            using (SqliteCommand cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE sessions SET status = 'idle', updated_at = $now WHERE status = 'running';";
                cmd.Parameters.AddWithValue("$now", now);
                cmd.ExecuteNonQuery();
            }

            int decisions;
            using (SqliteCommand cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    UPDATE decisions
                    SET status = 'cancelled',
                        resolved_by = 'runtime',
                        resolved_at = COALESCE(resolved_at, $now)
                    WHERE status = 'pending';
                    """;
                cmd.Parameters.AddWithValue("$now", now);
                decisions = cmd.ExecuteNonQuery();
            }

            using (SqliteCommand cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE mission_attempts SET status='Completed',completed_at=COALESCE((SELECT completed_at FROM turns WHERE id=mission_attempts.turn_id),$now) WHERE status='Running' AND turn_id IN (SELECT id FROM turns WHERE status='completed');";
                cmd.Parameters.AddWithValue("$now", now);
                cmd.ExecuteNonQuery();
            }
            using (SqliteCommand cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE mission_tasks SET status='Completed',summary=(SELECT assistant_text FROM turns WHERE id=(SELECT turn_id FROM mission_attempts a WHERE a.task_id=mission_tasks.id ORDER BY number DESC LIMIT 1)) WHERE status='Running' AND EXISTS (SELECT 1 FROM mission_attempts a WHERE a.task_id=mission_tasks.id AND a.status='Completed');";
                cmd.ExecuteNonQuery();
            }
            using (SqliteCommand cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE mission_attempts SET status='Failed',failure=COALESCE(failure,'Runtime restarted during agent execution. Inspect the worktree before retrying.'),completed_at=COALESCE(completed_at,$now) WHERE status='Running' AND (turn_id IS NULL OR turn_id IN (SELECT id FROM turns WHERE status IN ('interrupted','failed')));";
                cmd.Parameters.AddWithValue("$now", now);
                cmd.ExecuteNonQuery();
            }
            using (SqliteCommand cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE mission_tasks SET status='Failed',summary='Runtime restarted during agent execution. Inspect the worktree before retrying.' WHERE status='Running' AND EXISTS (SELECT 1 FROM mission_attempts a WHERE a.task_id=mission_tasks.id AND a.status='Failed');";
                cmd.ExecuteNonQuery();
            }
            using (SqliteCommand cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE missions SET status=CASE WHEN EXISTS (SELECT 1 FROM mission_tasks t WHERE t.mission_id=missions.id AND t.status='Failed') THEN 'Failed' WHEN NOT EXISTS (SELECT 1 FROM mission_tasks t WHERE t.mission_id=missions.id AND t.status<>'Completed') THEN 'Completed' WHEN EXISTS (SELECT 1 FROM mission_tasks t WHERE t.mission_id=missions.id AND t.status='Running') THEN 'Running' ELSE 'Pending' END,updated_at=$now,sequence=sequence+1 WHERE status='Running';";
                cmd.Parameters.AddWithValue("$now", now);
                cmd.ExecuteNonQuery();
            }

            foreach ((string missionId, string taskId, string status) in recoveredAttempts)
            {
                string kind = status == "Completed" ? "TaskCompleted" : "TaskFailed";
                string message = status == "Completed" ? "Task completed during startup recovery." : "Runtime restarted during agent execution. Inspect the worktree before retrying.";
                InsertMissionEvent(conn, tx, missionId, kind, status, message, taskId, DateTimeOffset.Parse(now));
            }
            foreach (string missionId in interruptedCandidates)
                InsertMissionEvent(conn, tx, missionId, "IntegrationCandidateBlocked", "Blocked",
                    "Runtime restarted while the integration candidate was being assembled. The task outputs remain available. Build a new candidate to retry.",
                    null, DateTimeOffset.Parse(now));

            tx.Commit();
            return (turns, decisions);
        }
    }
    /// <summary>
    /// Returns the workspace record for a normalized root, creating it when needed.
    /// </summary>
    public WorkspaceDto EnsureWorkspace(string rootPath)
    {
        string normalized = NormalizePath(rootPath);
        string name = Path.GetFileName(normalized.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(name)) name = normalized;

        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            WorkspaceDto? existing = FindWorkspaceByPathInternal(conn, normalized);
            if (existing is not null) return existing;

            WorkspaceDto created = new WorkspaceDto(
                Guid.NewGuid().ToString("N"),
                name,
                normalized,
                DateTimeOffset.UtcNow);

            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO workspaces (id, name, root_path, created_at)
                VALUES ($id, $name, $path, $createdAt);
                """;
            cmd.Parameters.AddWithValue("$id", created.Id);
            cmd.Parameters.AddWithValue("$name", created.Name);
            cmd.Parameters.AddWithValue("$path", created.RootPath);
            cmd.Parameters.AddWithValue("$createdAt", created.CreatedAt.ToString("O"));
            cmd.ExecuteNonQuery();
            return created;
        }
    }
    /// <summary>
    /// Returns persisted workspaces ordered by display name.
    /// </summary>
    public IReadOnlyList<WorkspaceDto> ListWorkspaces()
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, root_path, created_at FROM workspaces ORDER BY name ASC;";
            using SqliteDataReader reader = cmd.ExecuteReader();
            List<WorkspaceDto> list = new();
            while (reader.Read())
                list.Add(ReadWorkspace(reader));
            return list;
        }
    }
    /// <summary>
    /// Creates a session row with a unique short identifier and initial execution modes.
    /// </summary>
    public SessionDto CreateSession(
        string workspaceId,
        string provider,
        string cwd,
        string? engineSessionId = null,
        string? title = null,
        string? preferredShortId = null,
        DateTimeOffset? createdAt = null,
        PermissionMode permissionMode = PermissionMode.Supervised,
        AgentTaskMode taskMode = AgentTaskMode.Build)
    {
        string normalizedCwd = NormalizePath(cwd);
        string resolvedTitle = string.IsNullOrWhiteSpace(title)
            ? Path.GetFileName(normalizedCwd.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            : title.Trim();
        if (string.IsNullOrWhiteSpace(resolvedTitle)) resolvedTitle = normalizedCwd;
        DateTimeOffset now = createdAt ?? DateTimeOffset.UtcNow;

        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            string shortId = ReserveShortIdInternal(conn, preferredShortId);
            SessionDto session = new SessionDto(
                Guid.NewGuid().ToString("N"),
                shortId,
                workspaceId,
                provider.ToLowerInvariant(),
                normalizedCwd,
                string.IsNullOrWhiteSpace(engineSessionId) ? null : engineSessionId.Trim(),
                resolvedTitle,
                SessionStatus.Idle,
                now,
                now,
                permissionMode,
                taskMode);

            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO sessions (id, short_id, workspace_id, provider, cwd, engine_session_id, title, status, created_at, updated_at, permission_mode, task_mode)
                VALUES ($id, $shortId, $workspaceId, $provider, $cwd, $engineSessionId, $title, $status, $createdAt, $updatedAt, $permissionMode, $taskMode);
                """;
            cmd.Parameters.AddWithValue("$id", session.Id);
            cmd.Parameters.AddWithValue("$shortId", session.ShortId);
            cmd.Parameters.AddWithValue("$workspaceId", session.WorkspaceId);
            cmd.Parameters.AddWithValue("$provider", session.Provider);
            cmd.Parameters.AddWithValue("$cwd", session.Cwd);
            cmd.Parameters.AddWithValue("$engineSessionId", (object?)session.EngineSessionId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$title", session.Title);
            cmd.Parameters.AddWithValue("$status", "idle");
            cmd.Parameters.AddWithValue("$createdAt", session.CreatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$updatedAt", session.UpdatedAt.ToString("O"));
            cmd.Parameters.AddWithValue("$permissionMode", session.PermissionMode.ToString());
            cmd.Parameters.AddWithValue("$taskMode", session.TaskMode.ToString());
            cmd.ExecuteNonQuery();
            return session;
        }
    }
    /// <summary>
    /// Updates one session's approval policy mode and returns the refreshed record.
    /// </summary>
    public SessionDto? UpdateSessionPermissionMode(string sessionId, PermissionMode mode)
    {
        string now = DateTimeOffset.UtcNow.ToString("O");
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE sessions
                SET permission_mode = $mode, updated_at = $now
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$mode", mode.ToString());
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$id", sessionId);
            cmd.ExecuteNonQuery();
        }
        return GetSession(sessionId);
    }
    /// <summary>
    /// Updates the persisted task mode for a session.
    /// </summary>
    /// <summary>
    /// Updates one session's task mode and returns the refreshed record.
    /// </summary>
    public SessionDto? UpdateSessionTaskMode(string sessionId, AgentTaskMode mode)
    {
        string now = DateTimeOffset.UtcNow.ToString("O");
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE sessions SET task_mode = $mode, updated_at = $now WHERE id = $id;";
            cmd.Parameters.AddWithValue("$mode", mode.ToString());
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$id", sessionId);
            cmd.ExecuteNonQuery();
        }
        return GetSession(sessionId);
    }
    /// <summary>
    /// Reads the durable task checklist for a session.
    /// </summary>
    /// <summary>
    /// Loads the durable task checklist for a session, returning an empty plan when absent.
    /// </summary>
    public TaskPlanDto GetTaskPlan(string sessionId)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT items_json, updated_at FROM task_plans WHERE session_id = $sessionId LIMIT 1;";
            cmd.Parameters.AddWithValue("$sessionId", sessionId);
            using SqliteDataReader reader = cmd.ExecuteReader();
            if (!reader.Read()) return new TaskPlanDto(sessionId, [], DateTimeOffset.UtcNow);
            IReadOnlyList<TaskPlanItemDto> items = JsonSerializer.Deserialize<List<TaskPlanItemDto>>(reader.GetString(0), PlanJsonOptions) ?? [];
            return new TaskPlanDto(sessionId, items, DateTimeOffset.Parse(reader.GetString(1)));
        }
    }

    /// <summary>Reads a task plan while validating a session reference in the same query.</summary>
    public TaskPlanDto GetTaskPlanForSessionReference(string sessionId)
    {
        string lookupId = string.IsNullOrWhiteSpace(sessionId) ? string.Empty : sessionId.Trim().TrimStart('#');
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT p.items_json, p.updated_at
                FROM sessions s
                LEFT JOIN task_plans p ON p.session_id = $sessionId
                WHERE s.id = $lookupId OR lower(s.short_id) = lower($lookupId)
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$sessionId", sessionId);
            cmd.Parameters.AddWithValue("$lookupId", lookupId);
            using SqliteDataReader reader = cmd.ExecuteReader();
            if (!reader.Read())
                throw new InvalidOperationException($"Session '{sessionId}' not found.");
            if (reader.IsDBNull(0) || reader.IsDBNull(1))
                return new TaskPlanDto(sessionId, [], DateTimeOffset.UtcNow);
            IReadOnlyList<TaskPlanItemDto> items = JsonSerializer.Deserialize<List<TaskPlanItemDto>>(reader.GetString(0), PlanJsonOptions) ?? [];
            return new TaskPlanDto(sessionId, items, DateTimeOffset.Parse(reader.GetString(1)));
        }
    }
    /// <summary>
    /// Replaces the durable task checklist for a session.
    /// </summary>
    /// <summary>
    /// Replaces the durable task checklist with the supplied ordered items.
    /// </summary>
    public TaskPlanDto SaveTaskPlan(string sessionId, IReadOnlyList<TaskPlanItemDto> items)
    {
        DateTimeOffset updatedAt = DateTimeOffset.UtcNow;
        string json = JsonSerializer.Serialize(items, PlanJsonOptions);
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO task_plans (session_id, items_json, updated_at) VALUES ($sessionId, $items, $updatedAt) ON CONFLICT(session_id) DO UPDATE SET items_json = excluded.items_json, updated_at = excluded.updated_at;";
            cmd.Parameters.AddWithValue("$sessionId", sessionId);
            cmd.Parameters.AddWithValue("$items", json);
            cmd.Parameters.AddWithValue("$updatedAt", updatedAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }
        return new TaskPlanDto(sessionId, items, updatedAt);
    }

    /// <summary>
    /// Stores checkpoint metadata for a repository tree object.
    /// </summary>
    public void InsertWorkspaceCheckpoint(string id, string repoPath, string label, string branch, string treeSha, DateTimeOffset createdAt)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO workspace_checkpoints (id, repo_path, label, branch, tree_sha, created_at) VALUES ($id, $repoPath, $label, $branch, $treeSha, $createdAt);";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$repoPath", repoPath);
            cmd.Parameters.AddWithValue("$label", label);
            cmd.Parameters.AddWithValue("$branch", branch);
            cmd.Parameters.AddWithValue("$treeSha", treeSha);
            cmd.Parameters.AddWithValue("$createdAt", createdAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Lists checkpoints recorded for a normalized repository path.
    /// </summary>
    public IReadOnlyList<(string Id, string RepoPath, string Label, string Branch, string TreeSha, DateTimeOffset CreatedAt)> ListWorkspaceCheckpoints(string repoPath)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, repo_path, label, branch, tree_sha, created_at FROM workspace_checkpoints WHERE repo_path = $repoPath ORDER BY created_at DESC;";
            cmd.Parameters.AddWithValue("$repoPath", repoPath);
            using SqliteDataReader reader = cmd.ExecuteReader();
            List<(string, string, string, string, string, DateTimeOffset)> checkpoints = [];
            while (reader.Read())
            {
                checkpoints.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    reader.GetString(4), DateTimeOffset.Parse(reader.GetString(5))));
            }
            return checkpoints;
        }
    }

    /// <summary>
    /// Looks up a checkpoint's repository and tree identifier by checkpoint ID.
    /// </summary>
    public (string RepoPath, string TreeSha)? GetWorkspaceCheckpoint(string id)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT repo_path, tree_sha FROM workspace_checkpoints WHERE id = $id LIMIT 1;";
            cmd.Parameters.AddWithValue("$id", id);
            using SqliteDataReader reader = cmd.ExecuteReader();
            return reader.Read() ? (reader.GetString(0), reader.GetString(1)) : null;
        }
    }
    /// <summary>
    /// Updates supplied session title, provider, and optional handoff details.
    /// </summary>
    public SessionDto? UpdateSessionDetails(string sessionId, string? title, string? provider, string? contextHandoff = null)
    {
        SessionDto? existing = GetSession(sessionId);
        if (existing is null) return null;
        string nextTitle = string.IsNullOrWhiteSpace(title) ? existing.Title : title.Trim();
        string nextProvider = string.IsNullOrWhiteSpace(provider) ? existing.Provider : provider.Trim().ToLowerInvariant();
        string now = DateTimeOffset.UtcNow.ToString("O");
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE sessions
                SET title = $title, provider = $provider,
                    engine_session_id = CASE WHEN provider <> $provider THEN NULL ELSE engine_session_id END,
                    context_handoff = CASE WHEN provider <> $provider THEN $contextHandoff ELSE context_handoff END,
                    updated_at = $now
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$title", nextTitle);
            cmd.Parameters.AddWithValue("$provider", nextProvider);
            cmd.Parameters.AddWithValue("$contextHandoff", (object?)contextHandoff ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$id", sessionId);
            cmd.ExecuteNonQuery();
        }
        return GetSession(sessionId);
    }
    /// <summary>
    /// Reads and clears a stored handoff note so it is delivered at most once.
    /// </summary>
    public string? ConsumeSessionContextHandoff(string sessionId)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteTransaction tx = conn.BeginTransaction();
            using SqliteCommand read = conn.CreateCommand();
            read.Transaction = tx;
            read.CommandText = "SELECT context_handoff FROM sessions WHERE id = $id;";
            read.Parameters.AddWithValue("$id", sessionId);
            string? context = read.ExecuteScalar() as string;
            if (context is not null)
            {
                using SqliteCommand clear = conn.CreateCommand();
                clear.Transaction = tx;
                clear.CommandText = "UPDATE sessions SET context_handoff = NULL WHERE id = $id;";
                clear.Parameters.AddWithValue("$id", sessionId);
                clear.ExecuteNonQuery();
            }
            tx.Commit();
            return context;
        }
    }
    /// <summary>
    /// Clears any stored context handoff note and returns the updated session.
    /// </summary>
    public SessionDto? ClearSessionContextHandoff(string sessionId)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE sessions SET context_handoff = NULL WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", sessionId);
            cmd.ExecuteNonQuery();
        }
        return GetSession(sessionId);
    }
    /// <summary>
    /// Creates or updates a persistent allow rule for a workspace and tool.
    /// The optional pattern is stored for clients that support pattern matching.
    /// </summary>
    public ApprovalRuleDto UpsertApprovalRule(string workspacePath, string toolName, string? pattern = null)
    {
        string normalizedWs = NormalizePath(workspacePath);
        string cleanTool = toolName.Trim();
        string? cleanPattern = string.IsNullOrWhiteSpace(pattern) ? null : pattern.Trim();

        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using (SqliteCommand find = conn.CreateCommand())
            {
                find.CommandText = """
                    SELECT id, workspace_path, tool_name, pattern, created_at
                    FROM approval_rules
                    WHERE lower(workspace_path) = lower($ws)
                      AND lower(tool_name) = lower($tool)
                      AND COALESCE(pattern, '') = COALESCE($pattern, '')
                    LIMIT 1;
                    """;
                find.Parameters.AddWithValue("$ws", normalizedWs);
                find.Parameters.AddWithValue("$tool", cleanTool);
                find.Parameters.AddWithValue("$pattern", (object?)cleanPattern ?? DBNull.Value);
                using SqliteDataReader r = find.ExecuteReader();
                if (r.Read())
                {
                    return new ApprovalRuleDto(
                        r.GetString(0),
                        r.GetString(1),
                        r.GetString(2),
                        r.IsDBNull(3) ? null : r.GetString(3),
                        DateTimeOffset.Parse(r.GetString(4)));
                }
            }

            ApprovalRuleDto created = new(
                Guid.NewGuid().ToString("N")[..12],
                normalizedWs,
                cleanTool,
                cleanPattern,
                DateTimeOffset.UtcNow);

            using SqliteCommand insert = conn.CreateCommand();
            insert.CommandText = """
                INSERT INTO approval_rules (id, workspace_path, tool_name, pattern, created_at)
                VALUES ($id, $ws, $tool, $pattern, $createdAt);
                """;
            insert.Parameters.AddWithValue("$id", created.Id);
            insert.Parameters.AddWithValue("$ws", created.WorkspacePath);
            insert.Parameters.AddWithValue("$tool", created.ToolName);
            insert.Parameters.AddWithValue("$pattern", (object?)created.Pattern ?? DBNull.Value);
            insert.Parameters.AddWithValue("$createdAt", created.CreatedAt.ToString("O"));
            insert.ExecuteNonQuery();
            return created;
        }
    }
    /// <summary>
    /// Checks for an exact tool rule scoped to the current workspace or a parent workspace.
    /// Patterned rules are excluded because this store does not evaluate their matching language.
    /// </summary>
    public bool HasMatchingApprovalRule(string cwd, string toolName)
    {
        if (string.IsNullOrWhiteSpace(cwd) || string.IsNullOrWhiteSpace(toolName))
            return false;
        string normalizedCwd = NormalizePath(cwd);
        string cleanTool = toolName.Trim();
        StringComparison cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT workspace_path
                FROM approval_rules
                WHERE lower(tool_name) = lower($tool)
                  AND pattern IS NULL;
                """;
            cmd.Parameters.AddWithValue("$tool", cleanTool);
            using SqliteDataReader reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string ws = reader.GetString(0);
                if (string.Equals(normalizedCwd, ws, cmp) ||
                    normalizedCwd.StartsWith(ws + Path.DirectorySeparatorChar, cmp))
                    return true;
            }
            return false;
        }
    }
    /// <summary>
    /// Lists persisted approval rules, optionally filtered to one workspace path.
    /// </summary>
    public IReadOnlyList<ApprovalRuleDto> ListApprovalRules(string? workspacePath = null)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            if (string.IsNullOrWhiteSpace(workspacePath))
            {
                cmd.CommandText = "SELECT id, workspace_path, tool_name, pattern, created_at FROM approval_rules ORDER BY created_at DESC;";
            }
            else
            {
                cmd.CommandText = """
                    SELECT id, workspace_path, tool_name, pattern, created_at
                    FROM approval_rules
                    WHERE lower(workspace_path) = lower($ws)
                    ORDER BY created_at DESC;
                    """;
                cmd.Parameters.AddWithValue("$ws", NormalizePath(workspacePath));
            }

            using SqliteDataReader reader = cmd.ExecuteReader();
            List<ApprovalRuleDto> list = new();
            while (reader.Read())
            {
                list.Add(new ApprovalRuleDto(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    DateTimeOffset.Parse(reader.GetString(4))));
            }
            return list;
        }
    }
    /// <summary>
    /// Deletes an approval rule by ID and reports whether a row was removed.
    /// </summary>
    public bool DeleteApprovalRule(string ruleId)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM approval_rules WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", ruleId.Trim());
            return cmd.ExecuteNonQuery() > 0;
        }
    }
    /// <summary>
    /// Lists persisted sessions, optionally restricted to a workspace ID.
    /// </summary>
    public IReadOnlyList<SessionDto> ListSessions(string? workspaceId = null)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            if (string.IsNullOrWhiteSpace(workspaceId))
            {
                cmd.CommandText = """
                    SELECT id, short_id, workspace_id, provider, cwd, engine_session_id, title, status, created_at, updated_at, permission_mode, task_mode
                    FROM sessions
                    ORDER BY updated_at DESC;
                    """;
            }
            else
            {
                cmd.CommandText = """
                    SELECT id, short_id, workspace_id, provider, cwd, engine_session_id, title, status, created_at, updated_at, permission_mode, task_mode
                    FROM sessions
                    WHERE workspace_id = $workspaceId
                    ORDER BY updated_at DESC;
                    """;
                cmd.Parameters.AddWithValue("$workspaceId", workspaceId);
            }

            using SqliteDataReader reader = cmd.ExecuteReader();
            List<SessionDto> list = new();
            while (reader.Read())
                list.Add(ReadSession(reader));
            return list;
        }
    }
    /// <summary>
    /// Looks up a session by its full ID or human-friendly short ID.
    /// </summary>
    public SessionDto? GetSession(string idOrShortId)
    {
        if (string.IsNullOrWhiteSpace(idOrShortId)) return null;
        string clean = idOrShortId.Trim().TrimStart('#');

        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, short_id, workspace_id, provider, cwd, engine_session_id, title, status, created_at, updated_at, permission_mode, task_mode
                FROM sessions
                WHERE id = $id OR lower(short_id) = lower($id)
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$id", clean);
            using SqliteDataReader reader = cmd.ExecuteReader();
            return reader.Read() ? ReadSession(reader) : null;
        }
    }
    /// <summary>
    /// Finds a session by provider and provider-native session identifier.
    /// </summary>
    public SessionDto? FindSessionByEngineId(string provider, string engineSessionId)
    {
        if (string.IsNullOrWhiteSpace(engineSessionId)) return null;
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, short_id, workspace_id, provider, cwd, engine_session_id, title, status, created_at, updated_at, permission_mode, task_mode
                FROM sessions
                WHERE provider = $provider AND engine_session_id = $engineSessionId
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$provider", provider.ToLowerInvariant());
            cmd.Parameters.AddWithValue("$engineSessionId", engineSessionId.Trim());
            using SqliteDataReader reader = cmd.ExecuteReader();
            return reader.Read() ? ReadSession(reader) : null;
        }
    }
    /// <summary>
    /// Updates the provider-native identifier associated with a runtime session.
    /// </summary>
    public SessionDto? UpdateSessionEngineId(string sessionId, string? engineSessionId)
    {
        string now = DateTimeOffset.UtcNow.ToString("O");
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE sessions
                SET engine_session_id = $engineSessionId, updated_at = $now
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$engineSessionId", (object?)engineSessionId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$id", sessionId);
            cmd.ExecuteNonQuery();
        }
        return GetSession(sessionId);
    }
    /// <summary>
    /// Moves a session to the supplied working directory and workspace record.
    /// </summary>
    public SessionDto? UpdateSessionCwd(string sessionId, string cwd, string workspaceId)
    {
        string now = DateTimeOffset.UtcNow.ToString("O");
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE sessions
                SET cwd = $cwd, workspace_id = $workspaceId, updated_at = $now
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$cwd", NormalizePath(cwd));
            cmd.Parameters.AddWithValue("$workspaceId", workspaceId);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$id", sessionId);
            cmd.ExecuteNonQuery();
        }
        return GetSession(sessionId);
    }
    /// <summary>
    /// Persists a session's current running or idle status.
    /// </summary>
    public SessionDto? UpdateSessionStatus(string sessionId, SessionStatus status)
    {
        string now = DateTimeOffset.UtcNow.ToString("O");
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE sessions
                SET status = $status, updated_at = $now
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$status", status == SessionStatus.Running ? "running" : "idle");
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$id", sessionId);
            cmd.ExecuteNonQuery();
        }
        return GetSession(sessionId);
    }
    /// <summary>
    /// Deletes a session and its associated persisted records where configured by schema.
    /// </summary>
    public bool DeleteSession(string sessionId)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM sessions WHERE id = $id OR lower(short_id) = lower($id);";
            cmd.Parameters.AddWithValue("$id", sessionId.Trim().TrimStart('#'));
            return cmd.ExecuteNonQuery() > 0;
        }
    }
    /// <summary>
    /// Binds a channel peer to a session and optionally makes that binding active.
    /// </summary>
    public void BindChannelSession(string channelType, string channelPeerId, string sessionId, bool setActive)
    {
        string now = DateTimeOffset.UtcNow.ToString("O");
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteTransaction tx = conn.BeginTransaction();

            if (setActive)
            {
                using SqliteCommand clear = conn.CreateCommand();
                clear.Transaction = tx;
                clear.CommandText = """
                    UPDATE channel_bindings
                    SET is_active = 0
                    WHERE channel_type = $type AND channel_peer_id = $peer;
                    """;
                clear.Parameters.AddWithValue("$type", channelType);
                clear.Parameters.AddWithValue("$peer", channelPeerId);
                clear.ExecuteNonQuery();
            }

            using (SqliteCommand upsert = conn.CreateCommand())
            {
                upsert.Transaction = tx;
                upsert.CommandText = """
                    INSERT INTO channel_bindings (channel_type, channel_peer_id, session_id, is_active, bound_at)
                    VALUES ($type, $peer, $sessionId, $active, $now)
                    ON CONFLICT(channel_type, channel_peer_id, session_id)
                    DO UPDATE SET is_active = CASE WHEN excluded.is_active = 1 THEN 1 ELSE channel_bindings.is_active END;
                    """;
                upsert.Parameters.AddWithValue("$type", channelType);
                upsert.Parameters.AddWithValue("$peer", channelPeerId);
                upsert.Parameters.AddWithValue("$sessionId", sessionId);
                upsert.Parameters.AddWithValue("$active", setActive ? 1 : 0);
                upsert.Parameters.AddWithValue("$now", now);
                upsert.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }
    /// <summary>
    /// Removes one channel peer's binding to the specified session.
    /// </summary>
    public void UnbindChannelSession(string channelType, string channelPeerId, string sessionId)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                DELETE FROM channel_bindings
                WHERE channel_type = $type AND channel_peer_id = $peer AND session_id = $sessionId;
                """;
            cmd.Parameters.AddWithValue("$type", channelType);
            cmd.Parameters.AddWithValue("$peer", channelPeerId);
            cmd.Parameters.AddWithValue("$sessionId", sessionId);
            cmd.ExecuteNonQuery();
        }
    }
    /// <summary>
    /// Returns the active session for a channel type and peer, if one is bound.
    /// </summary>
    public SessionDto? GetActiveChannelSession(string channelType, string channelPeerId)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT s.id, s.short_id, s.workspace_id, s.provider, s.cwd, s.engine_session_id, s.title, s.status, s.created_at, s.updated_at
                FROM channel_bindings b
                INNER JOIN sessions s ON s.id = b.session_id
                WHERE b.channel_type = $type AND b.channel_peer_id = $peer AND b.is_active = 1
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$type", channelType);
            cmd.Parameters.AddWithValue("$peer", channelPeerId);
            using SqliteDataReader reader = cmd.ExecuteReader();
            return reader.Read() ? ReadSession(reader) : null;
        }
    }
    /// <summary>
    /// Lists sessions bound to the specified channel peer.
    /// </summary>
    public IReadOnlyList<SessionDto> ListChannelSessions(string channelType, string channelPeerId)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT s.id, s.short_id, s.workspace_id, s.provider, s.cwd, s.engine_session_id, s.title, s.status, s.created_at, s.updated_at
                FROM channel_bindings b
                INNER JOIN sessions s ON s.id = b.session_id
                WHERE b.channel_type = $type AND b.channel_peer_id = $peer
                ORDER BY s.created_at DESC;
                """;
            cmd.Parameters.AddWithValue("$type", channelType);
            cmd.Parameters.AddWithValue("$peer", channelPeerId);
            using SqliteDataReader reader = cmd.ExecuteReader();
            List<SessionDto> list = new();
            while (reader.Read())
                list.Add(ReadSession(reader));
            return list;
        }
    }
    /// <summary>
    /// Persists a running turn record for a session and its prompt.
    /// </summary>
    public TurnDto CreateTurn(string sessionId, string prompt)
    {
        TurnDto turn = new TurnDto(
            Guid.NewGuid().ToString("N"),
            sessionId,
            prompt,
            TurnStatus.Running,
            null,
            null,
            DateTimeOffset.UtcNow,
            null);

        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO turns (id, session_id, prompt, status, assistant_text, error, started_at, completed_at)
                VALUES ($id, $sessionId, $prompt, 'running', NULL, NULL, $startedAt, NULL);
                """;
            cmd.Parameters.AddWithValue("$id", turn.Id);
            cmd.Parameters.AddWithValue("$sessionId", turn.SessionId);
            cmd.Parameters.AddWithValue("$prompt", turn.Prompt);
            cmd.Parameters.AddWithValue("$startedAt", turn.StartedAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }
        return turn;
    }
    /// <summary>
    /// Stores the final turn status, assistant text, error, and optional usage snapshot.
    /// </summary>
    public void CompleteTurn(string turnId, TurnStatus status, string? assistantText, string? error, TurnUsageDto? usage = null)
    {
        string statusStr = status switch
        {
            TurnStatus.Completed => "completed",
            TurnStatus.Interrupted => "interrupted",
            TurnStatus.Failed => "failed",
            _ => "running",
        };
        string now = DateTimeOffset.UtcNow.ToString("O");

        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE turns
                SET status = $status, assistant_text = $text, error = $error, completed_at = $now,
                    input_tokens = $input, output_tokens = $output, cache_read_tokens = $cacheRead,
                    cache_write_tokens = $cacheWrite, cost_usd = $cost, model = $model,
                    context_used_tokens = $contextUsed, context_window_tokens = $contextWindow,
                    models_json = $modelsJson
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$status", statusStr);
            cmd.Parameters.AddWithValue("$text", (object?)assistantText ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$error", (object?)error ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$input", (object?)usage?.InputTokens ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$output", (object?)usage?.OutputTokens ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cacheRead", (object?)usage?.CacheReadTokens ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cacheWrite", (object?)usage?.CacheWriteTokens ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cost", usage?.CostUsd is { } cost ? (double)cost : DBNull.Value);
            cmd.Parameters.AddWithValue("$model", (object?)usage?.Model ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$contextUsed", (object?)usage?.ContextUsedTokens ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$contextWindow", (object?)usage?.ContextWindowTokens ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$modelsJson", usage?.Models is { Count: > 0 } models
                ? JsonSerializer.Serialize(models, UsageJsonOptions)
                : DBNull.Value);
            cmd.Parameters.AddWithValue("$id", turnId);
            cmd.ExecuteNonQuery();
        }
    }
    /// <summary>
    /// Lists the most recent turns in a session, limited to the requested count.
    /// </summary>
    public IReadOnlyList<TurnDto> ListTurns(string sessionId, int limit = 50)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, session_id, prompt, status, assistant_text, error, started_at, completed_at,
                       input_tokens, output_tokens, cache_read_tokens, cache_write_tokens, cost_usd,
                       model, context_used_tokens, context_window_tokens, models_json
                FROM turns
                WHERE session_id = $sessionId
                ORDER BY started_at ASC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$sessionId", sessionId);
            cmd.Parameters.AddWithValue("$limit", limit);
            using SqliteDataReader reader = cmd.ExecuteReader();
            List<TurnDto> list = new();
            while (reader.Read())
                list.Add(ReadTurn(reader));
            return list;
        }
    }

    /// <summary>Lists turns for an ID or short ID without a separate session lookup.</summary>
    public IReadOnlyList<TurnDto> ListTurnsForSessionReference(string sessionId, int limit = 50)
    {
        string lookupId = string.IsNullOrWhiteSpace(sessionId) ? string.Empty : sessionId.Trim().TrimStart('#');
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT t.id, t.session_id, t.prompt, t.status, t.assistant_text, t.error, t.started_at, t.completed_at,
                       t.input_tokens, t.output_tokens, t.cache_read_tokens, t.cache_write_tokens, t.cost_usd,
                       t.model, t.context_used_tokens, t.context_window_tokens, t.models_json
                FROM sessions s
                JOIN turns t ON t.session_id = s.id
                WHERE s.id = $lookupId OR lower(s.short_id) = lower($lookupId)
                ORDER BY t.started_at ASC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$lookupId", lookupId);
            cmd.Parameters.AddWithValue("$limit", limit);
            using SqliteDataReader reader = cmd.ExecuteReader();
            List<TurnDto> list = new();
            while (reader.Read())
                list.Add(ReadTurn(reader));
            return list;
        }
    }

    /// <summary>Reads only the workflow result fields for a known turn identifier.</summary>
    public (TurnStatus Status, string? Error, string? AssistantText)? GetTurnResult(string turnId)
    {
        if (string.IsNullOrWhiteSpace(turnId)) return null;

        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT status, error, assistant_text FROM turns WHERE id = $id LIMIT 1;";
            cmd.Parameters.AddWithValue("$id", turnId);
            using SqliteDataReader reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;

            return (ReadTurnStatus(reader.GetString(0)),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2));
        }
    }

    internal IReadOnlyList<(string Prompt, string? AssistantText, bool IsRecent)> ReadHandoffTurns(
        string sessionId, int recentLimit, int messageLimit)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                WITH first_turn AS (
                    SELECT rowid FROM turns WHERE session_id = $sessionId
                    ORDER BY started_at, rowid LIMIT 1
                ), recent_turns AS (
                    SELECT rowid FROM turns WHERE session_id = $sessionId
                    ORDER BY started_at DESC, rowid DESC LIMIT $recentLimit
                ), handoff_turns AS (
                    SELECT rowid FROM first_turn
                    UNION
                    SELECT rowid FROM recent_turns
                )
                SELECT substr(t.prompt, 1, $readLimit),
                       substr(t.assistant_text, 1, $readLimit),
                       t.rowid IN (SELECT rowid FROM recent_turns)
                FROM handoff_turns h JOIN turns t ON t.rowid = h.rowid
                ORDER BY t.started_at, t.rowid;
                """;
            cmd.Parameters.AddWithValue("$sessionId", sessionId);
            cmd.Parameters.AddWithValue("$recentLimit", recentLimit);
            // One extra character lets the handoff mark a shortened message.
            cmd.Parameters.AddWithValue("$readLimit", messageLimit + 1);
            using SqliteDataReader reader = cmd.ExecuteReader();
            List<(string Prompt, string? AssistantText, bool IsRecent)> turns = [];
            while (reader.Read())
                turns.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetBoolean(2)));
            return turns;
        }
    }

    private sealed class UsageAccumulator
    {
        /// <summary>
        /// Input-token total accumulated from provider usage rows.
        /// </summary>
        public long InputTokens;
        /// <summary>
        /// Output-token total accumulated from provider usage rows.
        /// </summary>
        public long OutputTokens;
        /// <summary>
        /// Cache-read token total accumulated from provider usage rows.
        /// </summary>
        public long CacheReadTokens;
        /// <summary>
        /// Cache-write token total accumulated from provider usage rows.
        /// </summary>
        public long CacheWriteTokens;
        /// <summary>
        /// Sum of available provider-reported cost values.
        /// </summary>
        public decimal? CostUsd;
        /// <summary>
        /// Count of turns represented in the aggregate.
        /// </summary>
        public int TurnCount;
        /// <summary>
        /// Combines input, output, and cache counts.
        /// </summary>
        public long TotalTokens => InputTokens + OutputTokens + CacheReadTokens + CacheWriteTokens;
        /// <summary>
        /// Adds one provider usage record without changing the turn count.
        /// </summary>
        public void Add(long input, long output, long cacheRead, long cacheWrite, decimal? cost)
        {
            InputTokens += input;
            OutputTokens += output;
            CacheReadTokens += cacheRead;
            CacheWriteTokens += cacheWrite;
            if (cost is not null) CostUsd = (CostUsd ?? 0m) + cost.Value;
        }
        /// <summary>
        /// Adds one turn's usage and increments the represented turn count.
        /// </summary>
        public void AddTurn(TurnUsageDto usage)
        {
            Add(usage.InputTokens, usage.OutputTokens, usage.CacheReadTokens, usage.CacheWriteTokens, usage.CostUsd);
            TurnCount++;
        }
        /// <summary>
        /// Converts accumulated counters to the DTO used by runtime clients.
        /// </summary>
        public UsageTotalsDto ToTotals() =>
            new(InputTokens, OutputTokens, CacheReadTokens, CacheWriteTokens, CostUsd, TurnCount);
    }

    private sealed record UsageTurnRow(string SessionId, DateTimeOffset StartedAt, long RowId, TurnUsageDto Usage);
    /// <summary>
    /// Aggregates token and cost totals for the selected session.
    /// </summary>
    public SessionUsageDto? GetSessionUsage(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return null;

        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT s.id, s.short_id, s.workspace_id, s.provider, s.cwd, s.engine_session_id,
                       s.title, s.status, s.created_at, s.updated_at, s.permission_mode, s.task_mode,
                       t.rowid, t.input_tokens, t.output_tokens, t.cache_read_tokens,
                       t.cache_write_tokens, t.cost_usd, t.model, t.context_used_tokens, t.context_window_tokens,
                       CASE WHEN t.input_tokens IS NOT NULL OR t.output_tokens IS NOT NULL
                                 OR t.cache_read_tokens IS NOT NULL OR t.cache_write_tokens IS NOT NULL
                                 OR t.cost_usd IS NOT NULL OR t.model IS NOT NULL
                                 OR t.context_used_tokens IS NOT NULL OR t.context_window_tokens IS NOT NULL
                                 OR t.models_json IS NOT NULL THEN 1 ELSE 0 END
                FROM sessions s
                LEFT JOIN turns t ON t.session_id = s.id
                WHERE s.id = $id OR lower(s.short_id) = lower($id)
                ORDER BY t.started_at ASC, t.rowid ASC;
                """;
            cmd.Parameters.AddWithValue("$id", sessionId.Trim().TrimStart('#'));

            SessionDto? session = null;
            UsageAccumulator totals = new();
            long? latestContextUsedTokens = null;
            long? latestContextWindowTokens = null;
            string? latestModel = null;
            using SqliteDataReader reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                session ??= ReadSession(reader);
                if (reader.IsDBNull(12) || reader.GetInt64(21) == 0) continue;

                totals.Add(
                    reader.IsDBNull(13) ? 0 : reader.GetInt64(13),
                    reader.IsDBNull(14) ? 0 : reader.GetInt64(14),
                    reader.IsDBNull(15) ? 0 : reader.GetInt64(15),
                    reader.IsDBNull(16) ? 0 : reader.GetInt64(16),
                    reader.IsDBNull(17) ? null : (decimal)reader.GetDouble(17));
                totals.TurnCount++;
                latestModel = reader.IsDBNull(18) ? null : reader.GetString(18);
                latestContextUsedTokens = reader.IsDBNull(19) ? null : reader.GetInt64(19);
                latestContextWindowTokens = reader.IsDBNull(20) ? null : reader.GetInt64(20);
            }

            if (session is null) return null;
            return new SessionUsageDto(
                session.Id,
                session.Label,
                session.Provider,
                session.WorkspaceId,
                totals.ToTotals(),
                latestContextUsedTokens,
                latestContextWindowTokens,
                latestModel);
        }
    }
    /// <summary>
    /// Aggregates workspace usage across the requested recent-day window.
    /// </summary>
    public WorkspaceUsageDto? GetWorkspaceUsage(string workspaceId, int days = 14)
    {
        int clampedDays = Math.Clamp(days, 1, 90);
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            WorkspaceDto? workspace;
            using (SqliteCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT id, name, root_path, created_at FROM workspaces WHERE id = $id LIMIT 1;";
                cmd.Parameters.AddWithValue("$id", workspaceId);
                using SqliteDataReader reader = cmd.ExecuteReader();
                workspace = reader.Read() ? ReadWorkspace(reader) : null;
            }
            if (workspace is null) return null;

            Dictionary<string, SessionDto> sessionsById = new();
            using (SqliteCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT id, short_id, workspace_id, provider, cwd, engine_session_id, title, status, created_at, updated_at, permission_mode, task_mode
                    FROM sessions
                    WHERE workspace_id = $workspaceId;
                    """;
                cmd.Parameters.AddWithValue("$workspaceId", workspaceId);
                using SqliteDataReader reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    SessionDto s = ReadSession(reader);
                    sessionsById[s.Id] = s;
                }
            }

            using SqliteCommand turnsCmd = conn.CreateCommand();
            turnsCmd.CommandText = """
                SELECT t.rowid, t.session_id, t.started_at, t.input_tokens, t.output_tokens, t.cache_read_tokens,
                       t.cache_write_tokens, t.cost_usd, t.model, t.context_used_tokens, t.context_window_tokens, t.models_json
                FROM turns t
                JOIN sessions s ON s.id = t.session_id
                WHERE s.workspace_id = $workspaceId
                ORDER BY t.started_at ASC, t.rowid ASC;
                """;
            turnsCmd.Parameters.AddWithValue("$workspaceId", workspaceId);

            UsageAccumulator totals = new();
            Dictionary<string, UsageAccumulator> sessionTotals = new();
            Dictionary<string, UsageTurnRow> latestBySession = new();
            Dictionary<(string Model, string Provider), UsageAccumulator> modelTotals = new();

            DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow);
            DateOnly start = today.AddDays(-(clampedDays - 1));
            Dictionary<DateOnly, UsageAccumulator> dailyMap = new();
            foreach (UsageTurnRow row in ReadUsageRows(turnsCmd))
            {
                totals.AddTurn(row.Usage);
                DateOnly day = DateOnly.FromDateTime(row.StartedAt.UtcDateTime);
                if (day >= start && day <= today)
                {
                    if (!dailyMap.TryGetValue(day, out UsageAccumulator? dayTotal))
                    {
                        dayTotal = new UsageAccumulator();
                        dailyMap[day] = dayTotal;
                    }
                    dayTotal.AddTurn(row.Usage);
                }

                if (!sessionTotals.TryGetValue(row.SessionId, out UsageAccumulator? sa))
                {
                    sa = new UsageAccumulator();
                    sessionTotals[row.SessionId] = sa;
                }
                sa.AddTurn(row.Usage);
                latestBySession[row.SessionId] = row;

                string provider = sessionsById.TryGetValue(row.SessionId, out SessionDto? s) ? s.Provider : "unknown";
                if (row.Usage.Models is { Count: > 0 } modelEntries)
                {
                    foreach (ModelUsageDto m in modelEntries)
                    {
                        (string, string) key = (m.Model, provider);
                        if (!modelTotals.TryGetValue(key, out UsageAccumulator? ma))
                        {
                            ma = new UsageAccumulator();
                            modelTotals[key] = ma;
                        }
                        ma.Add(m.InputTokens, m.OutputTokens, m.CacheReadTokens, m.CacheWriteTokens, m.CostUsd);
                        ma.TurnCount++;
                    }
                }
                else
                {
                    (string, string) key = (row.Usage.Model ?? "unknown", provider);
                    if (!modelTotals.TryGetValue(key, out UsageAccumulator? ma))
                    {
                        ma = new UsageAccumulator();
                        modelTotals[key] = ma;
                    }
                    ma.AddTurn(row.Usage);
                }
            }

            List<SessionUsageDto> sessions = sessionTotals
                .OrderByDescending(p => p.Value.TotalTokens)
                .Select(p =>
                {
                    SessionDto? s = sessionsById.GetValueOrDefault(p.Key);
                    UsageTurnRow? latest = latestBySession.GetValueOrDefault(p.Key);
                    return new SessionUsageDto(
                        p.Key,
                        s?.Label ?? p.Key,
                        s?.Provider ?? "unknown",
                        workspace.Id,
                        p.Value.ToTotals(),
                        latest?.Usage.ContextUsedTokens,
                        latest?.Usage.ContextWindowTokens,
                        latest?.Usage.Model);
                })
                .ToList();

            List<ModelUsageTotalsDto> models = modelTotals
                .OrderByDescending(p => p.Value.TotalTokens)
                .Select(p => new ModelUsageTotalsDto(p.Key.Model, p.Key.Provider, p.Value.ToTotals()))
                .ToList();

            List<DailyUsageDto> daily = new();
            for (int i = 0; i < clampedDays; i++)
            {
                DateOnly day = start.AddDays(i);
                string key = day.ToString("yyyy-MM-dd");
                UsageAccumulator acc = dailyMap.TryGetValue(day, out UsageAccumulator? found) ? found : new UsageAccumulator();
                daily.Add(new DailyUsageDto(key, acc.ToTotals()));
            }

            return new WorkspaceUsageDto(
                workspace.Id,
                workspace.Name,
                clampedDays,
                totals.ToTotals(),
                sessions,
                models,
                daily);
        }
    }

    private static IEnumerable<UsageTurnRow> ReadUsageRows(SqliteCommand cmd)
    {
        using SqliteDataReader reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            TurnUsageDto? usage = ReadUsage(reader, 3);
            if (usage is null) continue;

            yield return new UsageTurnRow(
                reader.GetString(1),
                DateTimeOffset.Parse(reader.GetString(2)),
                reader.GetInt64(0),
                usage);
        }
    }
    /// <summary>
    /// Persists the initial state and payload of an approval or question decision.
    /// </summary>
    public void InsertDecision(PendingDecisionDto decision)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO decisions (id, session_id, turn_id, kind, source, cwd, tool_name, payload_json, status, created_at)
                VALUES ($id, $sessionId, $turnId, $kind, $source, $cwd, $toolName, $payload, 'pending', $createdAt);
                """;
            cmd.Parameters.AddWithValue("$id", decision.Id);
            cmd.Parameters.AddWithValue("$sessionId", (object?)decision.SessionId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$turnId", (object?)decision.TurnId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$kind", decision.Kind == DecisionKind.Question ? "question" : "approval");
            cmd.Parameters.AddWithValue("$source", decision.Source);
            cmd.Parameters.AddWithValue("$cwd", decision.Cwd);
            cmd.Parameters.AddWithValue("$toolName", decision.ToolName);
            cmd.Parameters.AddWithValue("$payload", decision.Payload.ValueKind == System.Text.Json.JsonValueKind.Undefined ? "{}" : decision.Payload.GetRawText());
            cmd.Parameters.AddWithValue("$createdAt", decision.CreatedAt.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }
    /// <summary>
    /// Persists the final decision status, actor, and optional serialized response.
    /// </summary>
    public void ResolveDecision(string decisionId, string status, string resolvedBy, string? resolutionJson)
    {
        string now = DateTimeOffset.UtcNow.ToString("O");
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE decisions
                SET status = $status, resolved_by = $resolvedBy, resolution_json = $resolution, resolved_at = $now
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$status", status);
            cmd.Parameters.AddWithValue("$resolvedBy", resolvedBy);
            cmd.Parameters.AddWithValue("$resolution", (object?)resolutionJson ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$id", decisionId);
            cmd.ExecuteNonQuery();
        }
    }
    /// <summary>
    /// Returns the persisted status for a decision ID, or null when it is unknown.
    /// </summary>
    public string? GetDecisionStatus(string decisionId)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT status FROM decisions WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", decisionId);
            return cmd.ExecuteScalar() as string;
        }
    }

    private static WorkspaceDto? FindWorkspaceByPathInternal(SqliteConnection conn, string normalizedPath)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = OperatingSystem.IsWindows()
            ? "SELECT id, name, root_path, created_at FROM workspaces WHERE lower(root_path) = lower($path) LIMIT 1;"
            : "SELECT id, name, root_path, created_at FROM workspaces WHERE root_path = $path LIMIT 1;";
        cmd.Parameters.AddWithValue("$path", normalizedPath);
        using SqliteDataReader reader = cmd.ExecuteReader();
        return reader.Read() ? ReadWorkspace(reader) : null;
    }

    private static string ReserveShortIdInternal(SqliteConnection conn, string? preferred)
    {
        if (!string.IsNullOrWhiteSpace(preferred))
        {
            string clean = preferred.Trim().ToLowerInvariant();
            if (!ShortIdExistsInternal(conn, clean))
                return clean;
        }

        while (true)
        {
            Span<byte> bytes = stackalloc byte[3];
            RandomNumberGenerator.Fill(bytes);
            string candidate = Convert.ToHexString(bytes).ToLowerInvariant();
            if (!ShortIdExistsInternal(conn, candidate))
                return candidate;
        }
    }

    private static bool ShortIdExistsInternal(SqliteConnection conn, string shortId)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sessions WHERE lower(short_id) = lower($shortId) LIMIT 1;";
        cmd.Parameters.AddWithValue("$shortId", shortId);
        return cmd.ExecuteScalar() is not null;
    }

    private static WorkspaceDto ReadWorkspace(SqliteDataReader reader)
        => new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            DateTimeOffset.Parse(reader.GetString(3)));

    private static SessionDto ReadSession(SqliteDataReader reader)
    {
        SessionStatus status = string.Equals(reader.GetString(7), "running", StringComparison.OrdinalIgnoreCase)
            ? SessionStatus.Running
            : SessionStatus.Idle;
        PermissionMode mode = reader.FieldCount > 10 && !reader.IsDBNull(10) &&
            Enum.TryParse<PermissionMode>(reader.GetString(10), ignoreCase: true, out PermissionMode parsed)
            ? parsed
            : PermissionMode.Supervised;
        AgentTaskMode taskMode = reader.FieldCount > 11 && !reader.IsDBNull(11) &&
            Enum.TryParse<AgentTaskMode>(reader.GetString(11), ignoreCase: true, out AgentTaskMode parsedTaskMode)
            ? parsedTaskMode
            : AgentTaskMode.Build;
        return new SessionDto(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetString(6),
            status,
            DateTimeOffset.Parse(reader.GetString(8)),
            DateTimeOffset.Parse(reader.GetString(9)),
            mode,
            taskMode);
    }

    private static TurnDto ReadTurn(SqliteDataReader reader)
    {
        TurnStatus status = ReadTurnStatus(reader.GetString(3));
        return new TurnDto(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            status,
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            DateTimeOffset.Parse(reader.GetString(6)),
            reader.IsDBNull(7) ? null : DateTimeOffset.Parse(reader.GetString(7)),
            ReadTurnUsage(reader));
    }

    private static TurnStatus ReadTurnStatus(string value) => value.ToLowerInvariant() switch
    {
        "completed" => TurnStatus.Completed,
        "failed" => TurnStatus.Failed,
        "interrupted" => TurnStatus.Interrupted,
        _ => TurnStatus.Running,
    };

    private static TurnUsageDto? ReadTurnUsage(SqliteDataReader reader)
    {
        return ReadUsage(reader, 8);
    }

    /// <summary>
    /// Reads the nine-column usage projection beginning at the supplied reader ordinal.
    /// Returns null when every usage column is null and tolerates malformed per-model JSON.
    /// </summary>
    private static TurnUsageDto? ReadUsage(SqliteDataReader reader, int firstOrdinal)
    {
        bool any = false;
        for (int i = firstOrdinal; i < firstOrdinal + 9; i++)
        {
            if (!reader.IsDBNull(i)) { any = true; break; }
        }
        if (!any) return null;

        int modelsOrdinal = firstOrdinal + 8;
        IReadOnlyList<ModelUsageDto>? models = null;
        if (!reader.IsDBNull(modelsOrdinal))
        {
            try { models = JsonSerializer.Deserialize<List<ModelUsageDto>>(reader.GetString(modelsOrdinal), UsageJsonOptions); }
            catch (JsonException) { models = null; }
        }

        return new TurnUsageDto(
            reader.IsDBNull(firstOrdinal) ? 0 : reader.GetInt64(firstOrdinal),
            reader.IsDBNull(firstOrdinal + 1) ? 0 : reader.GetInt64(firstOrdinal + 1),
            reader.IsDBNull(firstOrdinal + 2) ? 0 : reader.GetInt64(firstOrdinal + 2),
            reader.IsDBNull(firstOrdinal + 3) ? 0 : reader.GetInt64(firstOrdinal + 3),
            reader.IsDBNull(firstOrdinal + 4) ? null : (decimal)reader.GetDouble(firstOrdinal + 4),
            reader.IsDBNull(firstOrdinal + 5) ? null : reader.GetString(firstOrdinal + 5),
            reader.IsDBNull(firstOrdinal + 6) ? null : reader.GetInt64(firstOrdinal + 6),
            reader.IsDBNull(firstOrdinal + 7) ? null : reader.GetInt64(firstOrdinal + 7),
            models);
    }
    public IReadOnlyList<VillageDistrictDto> ListVillageDistricts()
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, slug, name, role, category, provider, system_prompt, keywords_json,
                       grid_x, grid_y, level, missions_completed, is_town_hall, active_session_id
                FROM village_districts
                ORDER BY is_town_hall DESC, name ASC;
                """;
            using SqliteDataReader reader = cmd.ExecuteReader();
            List<VillageDistrictDto> list = [];
            while (reader.Read())
                list.Add(ReadVillageDistrict(reader));
            return list;
        }
    }
    /// <summary>
    /// Creates or updates a district definition and returns the stored values.
    /// Existing mission counters and active session remain unchanged on definition updates.
    /// </summary>
    public VillageDistrictDto UpsertVillageDistrict(UpsertVillageDistrictRequest req)
    {
        string id = string.IsNullOrWhiteSpace(req.Id) ? Guid.NewGuid().ToString("N")[..12] : req.Id.Trim();
        string slug = req.Slug.Trim().ToLowerInvariant();
        string keywordsJson = JsonSerializer.Serialize(req.Keywords ?? []);

        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO village_districts (
                    id, slug, name, role, category, provider, system_prompt, keywords_json,
                    grid_x, grid_y, level, missions_completed, is_town_hall, active_session_id
                )
                VALUES (
                    $id, $slug, $name, $role, $category, $provider, $systemPrompt, $keywordsJson,
                    $gridX, $gridY, 1, 0, $isTownHall, NULL
                )
                ON CONFLICT(id) DO UPDATE SET
                    slug = excluded.slug,
                    name = excluded.name,
                    role = excluded.role,
                    category = excluded.category,
                    provider = excluded.provider,
                    system_prompt = excluded.system_prompt,
                    keywords_json = excluded.keywords_json,
                    grid_x = excluded.grid_x,
                    grid_y = excluded.grid_y,
                    is_town_hall = excluded.is_town_hall;
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$slug", slug);
            cmd.Parameters.AddWithValue("$name", req.Name.Trim());
            cmd.Parameters.AddWithValue("$role", req.Role.Trim());
            cmd.Parameters.AddWithValue("$category", req.Category.Trim());
            cmd.Parameters.AddWithValue("$provider", req.Provider.Trim().ToLowerInvariant());
            cmd.Parameters.AddWithValue("$systemPrompt", req.SystemPrompt ?? "");
            cmd.Parameters.AddWithValue("$keywordsJson", keywordsJson);
            cmd.Parameters.AddWithValue("$gridX", req.GridX);
            cmd.Parameters.AddWithValue("$gridY", req.GridY);
            cmd.Parameters.AddWithValue("$isTownHall", req.IsTownHall ? 1 : 0);
            cmd.ExecuteNonQuery();
        }

        return ListVillageDistricts().First(d => d.Id == id);
    }
    public bool DeleteVillageDistrict(string districtId)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM village_districts WHERE id = $id AND is_town_hall = 0;";
            cmd.Parameters.AddWithValue("$id", districtId);
            return cmd.ExecuteNonQuery() > 0;
        }
    }
    /// <summary>
    /// Increments the district mission count and records its active session.
    /// Recomputes level from the new count and returns the refreshed district, if present.
    /// </summary>
    public VillageDistrictDto? RecordVillageDistrictMission(string districtId, string sessionId)
    {
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE village_districts
                SET missions_completed = missions_completed + 1,
                    level = 1 + ((missions_completed + 1) / 3),
                    active_session_id = $sessionId
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$sessionId", sessionId);
            cmd.Parameters.AddWithValue("$id", districtId);
            cmd.ExecuteNonQuery();
        }

        return ListVillageDistricts().FirstOrDefault(d => d.Id == districtId);
    }

    private static VillageDistrictDto ReadVillageDistrict(SqliteDataReader reader)
    {
        IReadOnlyList<string> keywords = [];
        try
        {
            keywords = JsonSerializer.Deserialize<List<string>>(reader.GetString(7)) ?? [];
        }
        catch { /* fallback to empty */ }

        return new VillageDistrictDto(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            keywords,
            reader.GetInt32(8),
            reader.GetInt32(9),
            reader.GetInt32(10),
            reader.GetInt32(11),
            reader.GetInt32(12) != 0,
            reader.IsDBNull(13) ? null : reader.GetString(13),
            "Idle");
    }

    private static string NormalizePath(string path)
        => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    public void Dispose()
    {
        // Connections are short-lived and unpooled so database files can be cleanly moved/removed.
    }
}
