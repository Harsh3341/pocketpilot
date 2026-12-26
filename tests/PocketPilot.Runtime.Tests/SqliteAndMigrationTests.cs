using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;
/// <summary>
/// Represents the SqliteAndMigrationTests type in PocketPilot.
/// It groups related behavior and data used by the application.
/// </summary>
public sealed class SqliteAndMigrationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "pp-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _projectDir;
    /// <summary>
    /// Provides the documented public member of this PocketPilot type.
    /// Callers use it as part of the application API.
    /// </summary>
    public SqliteAndMigrationTests()
    {
        Directory.CreateDirectory(_tempDir);
        _projectDir = Path.Combine(_tempDir, "repo-alpha");
        Directory.CreateDirectory(_projectDir);
    }
    /// <summary>
    /// Performs the LegacyJsonMigrator_ImportsSessionsIdempotentlyAndCreatesBackup operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void LegacyJsonMigrator_ImportsSessionsIdempotentlyAndCreatesBackup()
    {
        string legacyJson = JsonSerializer.Serialize(new
        {
            chats = new Dictionary<string, object>
            {
                ["12345"] = new
                {
                    activeId = "abc123",
                    sessions = new object[]
                    {
                        new
                        {
                            id = "abc123",
                            engine = "claude",
                            cwd = _projectDir,
                            engineSessionId = "claude-conv-0001",
                            title = "Auth fix",
                            createdAt = DateTimeOffset.UtcNow.AddHours(-2),
                        },
                        new
                        {
                            id = "def456",
                            engine = "codex",
                            cwd = _projectDir,
                            engineSessionId = "codex-thread-0002",
                            title = "Codex review",
                            createdAt = DateTimeOffset.UtcNow.AddHours(-1),
                        },
                    },
                },
            },
        });

        File.WriteAllText(Path.Combine(_tempDir, "state.json"), legacyJson);

        using SqliteSessionStore store = new SqliteSessionStore(_tempDir);
        LegacyJsonMigrator.MigrationResult first = LegacyJsonMigrator.MigrateIfNeeded(_tempDir, store);
        Assert.True(first.Migrated);
        Assert.Equal(2, first.ImportedSessions);
        Assert.NotNull(first.BackupPath);
        Assert.True(File.Exists(first.BackupPath));

        LegacyJsonMigrator.MigrationResult second = LegacyJsonMigrator.MigrateIfNeeded(_tempDir, store);
        Assert.False(second.Migrated);
        Assert.Equal(0, second.ImportedSessions);

        IReadOnlyList<SessionDto> sessions = store.ListSessions();
        Assert.Equal(2, sessions.Count);
        Assert.Contains(sessions, s => s.ShortId == "abc123" && s.EngineSessionId == "claude-conv-0001" && s.Provider == "claude");
        Assert.Contains(sessions, s => s.ShortId == "def456" && s.EngineSessionId == "codex-thread-0002" && s.Provider == "codex");

        SessionDto? active = store.GetActiveChannelSession("telegram", "12345");
        Assert.NotNull(active);
        Assert.Equal("abc123", active.ShortId);

        IReadOnlyList<SessionDto> bound = store.ListChannelSessions("telegram", "12345");
        Assert.Equal(2, bound.Count);
    }
    /// <summary>
    /// Performs the RecoverInterruptedState_MarksRunningTurnsInterruptedAndPendingDecisionsCancelled operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void RecoverInterruptedState_MarksRunningTurnsInterruptedAndPendingDecisionsCancelled()
    {
        using SqliteSessionStore store = new SqliteSessionStore(_tempDir);
        WorkspaceDto ws = store.EnsureWorkspace(_projectDir);
        SessionDto session = store.CreateSession(ws.Id, "claude", _projectDir);
        store.UpdateSessionStatus(session.Id, SessionStatus.Running);
        TurnDto turn = store.CreateTurn(session.Id, "Run tests");

        PendingDecisionDto decision = new PendingDecisionDto(
            "dec001",
            session.Id,
            turn.Id,
            DecisionKind.Approval,
            "claude",
            _projectDir,
            "Bash",
            JsonDocument.Parse("{\"command\":\"dotnet test\"}").RootElement.Clone(),
            session.Label,
            false,
            DateTimeOffset.UtcNow);
        store.InsertDecision(decision);

        (int interruptedTurns, int cancelledDecisions) = store.RecoverInterruptedState();
        Assert.Equal(1, interruptedTurns);
        Assert.Equal(1, cancelledDecisions);

        SessionDto? recoveredSession = store.GetSession(session.Id);
        Assert.NotNull(recoveredSession);
        Assert.Equal(SessionStatus.Idle, recoveredSession.Status);

        TurnDto recoveredTurn = Assert.Single(store.ListTurns(session.Id));
        Assert.Equal(TurnStatus.Interrupted, recoveredTurn.Status);
        Assert.NotNull(recoveredTurn.CompletedAt);

        Assert.Equal("cancelled", store.GetDecisionStatus("dec001"));
    }
    /// <summary>
    /// Performs the CompleteTurn_PersistsUsageAndListTurnsReturnsIt operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void CompleteTurn_PersistsUsageAndListTurnsReturnsIt()
    {
        using SqliteSessionStore store = new SqliteSessionStore(_tempDir);
        WorkspaceDto ws = store.EnsureWorkspace(_projectDir);
        SessionDto session = store.CreateSession(ws.Id, "claude", _projectDir);
        TurnDto turn = store.CreateTurn(session.Id, "hi");
        TurnUsageDto usage = new(1200, 300, 4000, 50, 0.12m, "claude-opus-5-5", 5250, 200000,
            [new ModelUsageDto("claude-opus-5-5", 1200, 300, 4000, 50, 0.12m, 200000)]);

        store.CompleteTurn(turn.Id, TurnStatus.Failed, "partial", "boom", usage);

        TurnDto stored = Assert.Single(store.ListTurns(session.Id));
        Assert.NotNull(stored.Usage);
        Assert.Equal(1200, stored.Usage!.InputTokens);
        Assert.Equal(0.12m, stored.Usage.CostUsd);
        Assert.Equal("claude-opus-5-5", stored.Usage.Model);
        Assert.Equal(5250, stored.Usage.ContextUsedTokens);
        Assert.Equal(200000, stored.Usage.ContextWindowTokens);
        Assert.Equal("claude-opus-5-5", stored.Usage.Models!.Single().Model);
    }

    [Theory]
    [InlineData(TurnStatus.Completed, "answer", null)]
    [InlineData(TurnStatus.Failed, "partial answer", "provider failed")]
    public void GetTurnResult_ReadsWorkflowFieldsAndReturnsNullForMissingTurn(TurnStatus status, string answer, string? error)
    {
        using SqliteSessionStore store = new SqliteSessionStore(_tempDir);
        WorkspaceDto workspace = store.EnsureWorkspace(_projectDir);
        SessionDto session = store.CreateSession(workspace.Id, "claude", _projectDir);
        TurnDto turn = store.CreateTurn(session.Id, new string('p', 32_000));
        store.CompleteTurn(turn.Id, status, answer, error);

        (TurnStatus Status, string? Error, string? AssistantText)? result = store.GetTurnResult(turn.Id);

        Assert.Equal(status, result?.Status);
        Assert.Equal(error, result?.Error);
        Assert.Equal(answer, result?.AssistantText);
        Assert.Null(store.GetTurnResult("missing-turn"));
    }

    [Fact]
    public void SessionReferenceReadsPreserveIdShortIdAndMissingSemantics()
    {
        using SqliteSessionStore store = new SqliteSessionStore(_tempDir);
        WorkspaceDto workspace = store.EnsureWorkspace(_projectDir);
        SessionDto session = store.CreateSession(workspace.Id, "claude", _projectDir);
        TurnDto turn = store.CreateTurn(session.Id, "prompt");
        store.CompleteTurn(turn.Id, TurnStatus.Completed, "answer", null);

        Assert.Single(store.ListTurnsForSessionReference(session.Id));
        Assert.Single(store.ListTurnsForSessionReference(session.ShortId.ToUpperInvariant()));
        Assert.Single(store.ListTurnsForSessionReference($"#{session.ShortId}"));
        Assert.Empty(store.ListTurnsForSessionReference("missing-session"));
        Assert.Empty(store.ListTurnsForSessionReference("  "));
        SessionDto emptySession = store.CreateSession(workspace.Id, "claude", _projectDir);
        Assert.Empty(store.ListTurnsForSessionReference(emptySession.Id));
        Assert.Empty(store.GetTaskPlanForSessionReference(emptySession.Id).Items);

        TaskPlanItemDto item = new("plan-item", "Do the work");
        store.SaveTaskPlan(session.Id, [item]);
        Assert.Equal(item, Assert.Single(store.GetTaskPlanForSessionReference(session.Id).Items));
        Assert.Empty(store.GetTaskPlanForSessionReference(session.ShortId).Items);
        Assert.Empty(store.GetTaskPlanForSessionReference($"#{session.Id}").Items);
        Assert.Throws<InvalidOperationException>(() => store.GetTaskPlanForSessionReference("missing-session"));
    }
    /// <summary>
    /// Performs the TurnWithoutUsage_ReadsUsageAsNull operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void TurnWithoutUsage_ReadsUsageAsNull()
    {
        using SqliteSessionStore store = new SqliteSessionStore(_tempDir);
        WorkspaceDto ws = store.EnsureWorkspace(_projectDir);
        SessionDto session = store.CreateSession(ws.Id, "claude", _projectDir);
        TurnDto turn = store.CreateTurn(session.Id, "old");
        store.CompleteTurn(turn.Id, TurnStatus.Completed, "done", null);

        Assert.Null(Assert.Single(store.ListTurns(session.Id)).Usage);
    }
    /// <summary>
    /// Performs the LegacyTurnsTable_GetsUsageColumnsOnStartup operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void LegacyTurnsTable_GetsUsageColumnsOnStartup()
    {
        string dbPath = Path.Combine(_tempDir, "pocketpilot.db");
        using (Microsoft.Data.Sqlite.SqliteConnection conn = new($"Data Source={dbPath}"))
        {
            conn.Open();
            using Microsoft.Data.Sqlite.SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE turns (
                    id TEXT PRIMARY KEY, session_id TEXT NOT NULL, prompt TEXT NOT NULL,
                    status TEXT NOT NULL, assistant_text TEXT, error TEXT,
                    started_at TEXT NOT NULL, completed_at TEXT
                );
                """;
            cmd.ExecuteNonQuery();
        }

        using SqliteSessionStore store = new SqliteSessionStore(_tempDir);
        WorkspaceDto ws = store.EnsureWorkspace(_projectDir);
        SessionDto session = store.CreateSession(ws.Id, "claude", _projectDir);
        TurnDto turn = store.CreateTurn(session.Id, "migrated");
        store.CompleteTurn(turn.Id, TurnStatus.Completed, "ok", null,
            new TurnUsageDto(1, 2, 0, 0, null, null, null, null));

        TurnDto stored = Assert.Single(store.ListTurns(session.Id));
        Assert.Equal(1, stored.Usage!.InputTokens);
        Assert.Null(stored.Usage.CostUsd);
    }
    /// <summary>
    /// Performs the GetSessionUsage_SumsAllOutcomesAndUsesLatestTurnContext operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void GetSessionUsage_SumsAllOutcomesAndUsesLatestTurnContext()
    {
        using SqliteSessionStore store = new SqliteSessionStore(_tempDir);
        WorkspaceDto ws = store.EnsureWorkspace(_projectDir);
        SessionDto session = store.CreateSession(ws.Id, "claude", _projectDir);
        TurnDto t1 = store.CreateTurn(session.Id, "one");
        store.CompleteTurn(t1.Id, TurnStatus.Failed, null, "err",
            new TurnUsageDto(100, 10, 200, 0, 0.01m, "m1", 300, 200000));
        TurnDto t2 = store.CreateTurn(session.Id, "two");
        store.CompleteTurn(t2.Id, TurnStatus.Completed, "ok", null,
            new TurnUsageDto(50, 5, 0, 0, null, "m2", 60, 100000));
        store.CreateTurn(session.Id, "pending turn without usage");

        SessionUsageDto? usage = store.GetSessionUsage(session.Id);
        Assert.NotNull(usage);
        Assert.Equal(150, usage!.Totals.InputTokens);
        Assert.Equal(15, usage.Totals.OutputTokens);
        Assert.Equal(200, usage.Totals.CacheReadTokens);
        Assert.Equal(2, usage.Totals.TurnCount);
        Assert.Equal(0.01m, usage.Totals.CostUsd);
        Assert.Equal(60, usage.ContextUsedTokens);
        Assert.Equal(100000, usage.ContextWindowTokens);
        Assert.Equal("m2", usage.Model);
        Assert.Null(store.GetSessionUsage("missing-session"));
    }
    /// <summary>
    /// Performs the GetWorkspaceUsage_AggregatesAllTimeAndClampsDailyWindow operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    [Fact]
    public void GetWorkspaceUsage_AggregatesAllTimeAndClampsDailyWindow()
    {
        using SqliteSessionStore store = new SqliteSessionStore(_tempDir);
        WorkspaceDto ws = store.EnsureWorkspace(_projectDir);
        SessionDto s1 = store.CreateSession(ws.Id, "claude", _projectDir);
        SessionDto s2 = store.CreateSession(ws.Id, "codex", _projectDir);
        TurnDto t1 = store.CreateTurn(s1.Id, "one");
        store.CompleteTurn(t1.Id, TurnStatus.Completed, "ok", null,
            new TurnUsageDto(100, 10, 0, 0, 0.10m, "claude-opus-5-5", 100, 200000,
                [new ModelUsageDto("claude-opus-5-5", 100, 10, 0, 0, 0.10m, 200000)]));
        TurnDto t2 = store.CreateTurn(s2.Id, "two");
        store.CompleteTurn(t2.Id, TurnStatus.Interrupted, null, "stopped",
            new TurnUsageDto(200, 40, 100, 0, null, null, 300, 128000));

        WorkspaceUsageDto? usage = store.GetWorkspaceUsage(ws.Id, 90);
        Assert.NotNull(usage);
        Assert.Equal(90, usage!.Days);
        Assert.Equal(90, usage.Daily.Count);
        Assert.Equal(300, usage.Totals.InputTokens);
        Assert.Equal(2, usage.Totals.TurnCount);
        Assert.Equal(0.10m, usage.Totals.CostUsd);
        Assert.Equal(2, usage.Sessions.Count);
        Assert.Equal(s2.Id, usage.Sessions[0].SessionId);
        Assert.Contains(usage.Models, m => m.Model == "claude-opus-5-5" && m.Provider == "claude");
        Assert.Contains(usage.Models, m => m.Model == "unknown" && m.Provider == "codex");
        Assert.Equal(300, usage.Daily[^1].Totals.InputTokens);
        Assert.Equal(0, usage.Daily[0].Totals.TurnCount);
        Assert.Null(store.GetWorkspaceUsage("missing-workspace", 14));
    }
    /// <summary>
    /// Performs the Dispose operation.
    /// It exposes this behavior to callers of the containing type.
    /// </summary>
    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
