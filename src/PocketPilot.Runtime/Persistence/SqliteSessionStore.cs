using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PocketPilot.Contracts;
using PocketPilot.Core;

namespace PocketPilot.Runtime.Persistence;

/// <summary>
/// SQLite-backed store for workspaces, sessions, turns, decisions, and channel bindings.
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
    /// Gets, sets, or exposes the get member value.
    /// Callers use this member to access the containing type state.
    /// </summary>
    public string DatabasePath { get; }
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// Performs the SetMetadata operation.
    /// It exposes this behavior to callers of the containing type.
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

    /// <summary>
    /// Marks unfinished turns as interrupted and pending decisions as cancelled on startup.
    /// </summary>
    public (int InterruptedTurns, int CancelledDecisions) RecoverInterruptedState()
    {
        string now = DateTimeOffset.UtcNow.ToString("O");
        lock (_lock)
        {
            using SqliteConnection conn = OpenConnection();
            using SqliteTransaction tx = conn.BeginTransaction();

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

            tx.Commit();
            return (turns, decisions);
        }
    }
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// Performs the ListWorkspaces operation.
    /// It exposes this behavior to callers of the containing type.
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
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// Gets, sets, or exposes the contextHandoff member value.
    /// Callers use this member to access the containing type state.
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
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// Gets, sets, or exposes the pattern member value.
    /// Callers use this member to access the containing type state.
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
    /// Performs the HasMatchingApprovalRule operation.
    /// It exposes this behavior to callers of the containing type.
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
                WHERE lower(tool_name) = lower($tool);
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
    /// Performs the ListApprovalRules operation.
    /// It exposes this behavior to callers of the containing type.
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
    /// Performs the DeleteApprovalRule operation.
    /// It exposes this behavior to callers of the containing type.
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
    /// Performs the ListSessions operation.
    /// It exposes this behavior to callers of the containing type.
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
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// Performs the DeleteSession operation.
    /// It exposes this behavior to callers of the containing type.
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
    /// Performs the BindChannelSession operation.
    /// It exposes this behavior to callers of the containing type.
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
    /// Performs the UnbindChannelSession operation.
    /// It exposes this behavior to callers of the containing type.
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
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// Performs the ListChannelSessions operation.
    /// It exposes this behavior to callers of the containing type.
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
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// Performs the CompleteTurn operation.
    /// It exposes this behavior to callers of the containing type.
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
    /// Performs the ListTurns operation.
    /// It exposes this behavior to callers of the containing type.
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
        /// Gets, sets, or exposes the InputTokens member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public long InputTokens;
        /// <summary>
        /// Gets, sets, or exposes the OutputTokens member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public long OutputTokens;
        /// <summary>
        /// Gets, sets, or exposes the CacheReadTokens member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public long CacheReadTokens;
        /// <summary>
        /// Gets, sets, or exposes the CacheWriteTokens member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public long CacheWriteTokens;
        /// <summary>
        /// Gets, sets, or exposes the CostUsd member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public decimal? CostUsd;
        /// <summary>
        /// Gets, sets, or exposes the TurnCount member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public int TurnCount;
        /// <summary>
        /// Gets, sets, or exposes the CacheWriteTokens member value.
        /// Callers use this member to access the containing type state.
        /// </summary>
        public long TotalTokens => InputTokens + OutputTokens + CacheReadTokens + CacheWriteTokens;
        /// <summary>
        /// Performs the Add operation.
        /// It exposes this behavior to callers of the containing type.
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
        /// Performs the AddTurn operation.
        /// It exposes this behavior to callers of the containing type.
        /// </summary>
        public void AddTurn(TurnUsageDto usage)
        {
            Add(usage.InputTokens, usage.OutputTokens, usage.CacheReadTokens, usage.CacheWriteTokens, usage.CostUsd);
            TurnCount++;
        }
        /// <summary>
        /// Provides the documented public member of this PocketPilot type.
        /// Callers use it as part of the application API.
        /// </summary>
        public UsageTotalsDto ToTotals() =>
            new(InputTokens, OutputTokens, CacheReadTokens, CacheWriteTokens, CostUsd, TurnCount);
    }

    private sealed record UsageTurnRow(string SessionId, DateTimeOffset StartedAt, long RowId, TurnUsageDto Usage);
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// Gets, sets, or exposes the days member value.
    /// Callers use this member to access the containing type state.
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
            bool any = false;
            for (int i = 3; i <= 11; i++)
            {
                if (!reader.IsDBNull(i)) { any = true; break; }
            }
            if (!any) continue;

            IReadOnlyList<ModelUsageDto>? models = null;
            if (!reader.IsDBNull(11))
            {
                try { models = JsonSerializer.Deserialize<List<ModelUsageDto>>(reader.GetString(11), UsageJsonOptions); }
                catch (JsonException) { models = null; }
            }

            TurnUsageDto usage = new(
                reader.IsDBNull(3) ? 0 : reader.GetInt64(3),
                reader.IsDBNull(4) ? 0 : reader.GetInt64(4),
                reader.IsDBNull(5) ? 0 : reader.GetInt64(5),
                reader.IsDBNull(6) ? 0 : reader.GetInt64(6),
                reader.IsDBNull(7) ? null : (decimal)reader.GetDouble(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetInt64(9),
                reader.IsDBNull(10) ? null : reader.GetInt64(10),
                models);

            yield return new UsageTurnRow(
                reader.GetString(1),
                DateTimeOffset.Parse(reader.GetString(2)),
                reader.GetInt64(0),
                usage);
        }
    }
    /// <summary>
    /// Performs the InsertDecision operation.
    /// It exposes this behavior to callers of the containing type.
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
    /// Performs the ResolveDecision operation.
    /// It exposes this behavior to callers of the containing type.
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
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
        bool any = false;
        for (int i = 8; i <= 16; i++)
        {
            if (!reader.IsDBNull(i)) { any = true; break; }
        }
        if (!any) return null;

        IReadOnlyList<ModelUsageDto>? models = null;
        if (!reader.IsDBNull(16))
        {
            try { models = JsonSerializer.Deserialize<List<ModelUsageDto>>(reader.GetString(16), UsageJsonOptions); }
            catch (JsonException) { models = null; }
        }

        return new TurnUsageDto(
            reader.IsDBNull(8) ? 0 : reader.GetInt64(8),
            reader.IsDBNull(9) ? 0 : reader.GetInt64(9),
            reader.IsDBNull(10) ? 0 : reader.GetInt64(10),
            reader.IsDBNull(11) ? 0 : reader.GetInt64(11),
            reader.IsDBNull(12) ? null : (decimal)reader.GetDouble(12),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.IsDBNull(14) ? null : reader.GetInt64(14),
            reader.IsDBNull(15) ? null : reader.GetInt64(15),
            models);
    }
    /// <summary>
    /// Performs the ListVillageDistricts operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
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
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// <summary>
    /// Performs the DeleteVillageDistrict operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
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
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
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
    /// <summary>
    /// Performs the Dispose operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public void Dispose()
    {
        // Connections are short-lived and unpooled so database files can be cleanly moved/removed.
    }
}
