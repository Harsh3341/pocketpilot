using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Runtime.Persistence;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class SqliteAndMigrationTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "pp-test-" + Guid.NewGuid().ToString("N"));
    private readonly string _projectDir;

    public SqliteAndMigrationTests()
    {
        Directory.CreateDirectory(_tempDir);
        _projectDir = Path.Combine(_tempDir, "repo-alpha");
        Directory.CreateDirectory(_projectDir);
    }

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

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }
}
