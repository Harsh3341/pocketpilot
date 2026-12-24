# Token Usage Tracking Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Capture per-turn token usage from every provider, persist it in SQLite, expose session/workspace usage over IPC, and show a terminal-like chat status strip plus a workspace Usage dashboard in the Desktop IDE.

**Architecture:** Providers publish a normalized `TurnUsageEvent`; the runtime keeps the latest snapshot per turn, persists it with the turn on every outcome, and includes it on terminal events. `usage.session` and `usage.workspace` IPC methods read aggregated data from `SqliteSessionStore`. The desktop store derives the chat strip and renders a new `UsagePane` tab.

**Tech Stack:** .NET 10, xUnit, SQLite (`Microsoft.Data.Sqlite`), JSON-RPC 2.0 IPC, React 19, TypeScript, Zustand, Tailwind CSS v4.

**Spec:** `docs/superpowers/specs/2026-12-25-token-usage-design.md`

## Global Constraints

- `.NET 10` runtime stays authoritative; Electron/React is a thin UI.
- Zero C# and TypeScript compiler warnings.
- Existing `pocketpilot.db` files must upgrade in place with no manual steps.
- Missing or malformed provider usage must never fail, delay, or alter a turn.
- Never fabricate cost or context window; render `—` / hide when null.
- Usage is recorded and counted for completed, failed, and interrupted turns.
- Workspace totals, per-session, and per-model are all-time; only the daily series is limited to `days` (default 14, clamped 1..90), UTC dates.
- `InputTokens` is uncached input for every provider; total prompt = `InputTokens + CacheReadTokens + CacheWriteTokens`.
- Costs are labeled estimated; no pricing table.
- Branch `F-token-usage`; commits must have no AI attribution lines.
- No new NuGet/npm dependencies; daily strip uses plain divs.

## Review Focus

- Provider emits malformed/missing usage or a result event with no usage fields → turn still completes, usage is omitted, no exception escapes parsing.
- Codex reports thread-cumulative totals repeatedly → per-turn storage must not double-count, and multiple notifications in one turn must accumulate.
- Mixed providers with null costs → session/workspace/per-model cost sums ignore nulls, return null when all null, and UI hides cost instead of showing `$0.00`.
- Opening a legacy database without usage columns → migration adds columns, old turns read as `Usage = null`, aggregation skips them safely.
- Failed/interrupted turn with usage → persisted and counted, and the live `turn_usage` snapshot is not double-counted after the terminal event refreshes persisted totals.

---

### Task 1: Contracts for usage DTOs and events

**Files:**
- Modify: `src/PocketPilot.Contracts/Models.cs`
- Modify: `src/PocketPilot.Contracts/RuntimeEvents.cs`
- Test: `tests/PocketPilot.Runtime.Tests/ApprovalAndRuntimeTests.cs` (round-trip JSON test)

**Interfaces:**
- Consumes: existing `TurnDto`, `RuntimeEvent` polymorphic hierarchy.
- Produces:
  - `ModelUsageDto(string Model, long InputTokens, long OutputTokens, long CacheReadTokens, long CacheWriteTokens, decimal? CostUsd, long? ContextWindowTokens)`
  - `TurnUsageDto(long InputTokens, long OutputTokens, long CacheReadTokens, long CacheWriteTokens, decimal? CostUsd, string? Model, long? ContextUsedTokens, long? ContextWindowTokens, IReadOnlyList<ModelUsageDto>? Models = null)`
  - `UsageTotalsDto(long InputTokens, long OutputTokens, long CacheReadTokens, long CacheWriteTokens, decimal? CostUsd, int TurnCount)`
  - `SessionUsageDto(string SessionId, string SessionLabel, string Provider, string WorkspaceId, UsageTotalsDto Totals, long? ContextUsedTokens, long? ContextWindowTokens, string? Model)`
  - `ModelUsageTotalsDto(string Model, string Provider, UsageTotalsDto Totals)`
  - `DailyUsageDto(string Date, UsageTotalsDto Totals)`
  - `WorkspaceUsageDto(string WorkspaceId, string WorkspaceName, int Days, UsageTotalsDto Totals, IReadOnlyList<SessionUsageDto> Sessions, IReadOnlyList<ModelUsageTotalsDto> Models, IReadOnlyList<DailyUsageDto> Daily)`
  - `TurnDto.Usage` (`TurnUsageDto?`, default null)
  - `TurnUsageEvent(string SessionId, string TurnId, TurnUsageDto Usage, DateTimeOffset Timestamp)` → discriminator `"turn_usage"`
  - `TurnCompletedEvent.Usage` and `TurnFailedEvent.Usage` (`TurnUsageDto? = null`)

- [ ] **Step 1: Write the failing test**

Add to `ApprovalAndRuntimeTests`:

```csharp
[Fact]
public void RuntimeEvents_SerializeUsageFieldsAndPolymorphicDiscriminator()
{
    TurnUsageDto usage = new(100, 20, 300, 10, 0.05m, "claude-opus-5-5", 410, 200000,
        [new ModelUsageDto("claude-opus-5-5", 100, 20, 300, 10, 0.05m, 200000)]);
    var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    string json = JsonSerializer.Serialize<RuntimeEvent>(
        new TurnUsageEvent("s1", "t1", usage, DateTimeOffset.UtcNow), options);

    Assert.Contains("\"type\":\"turn_usage\"", json);
    Assert.Contains("\"cacheReadTokens\":300", json);
    RuntimeEvent back = JsonSerializer.Deserialize<RuntimeEvent>(json, options)!;
    TurnUsageEvent ev = Assert.IsType<TurnUsageEvent>(back);
    Assert.Equal(0.05m, ev.Usage.CostUsd);
    Assert.Equal("claude-opus-5-5", ev.Usage.Models!.Single().Model);
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj -c Release --filter "FullyQualifiedName~RuntimeEvents_SerializeUsageFields"`
Expected: FAIL — `TurnUsageEvent` / `TurnUsageDto` do not exist.

- [ ] **Step 3: Add the records and event types**

In `Models.cs`, add the records listed in Interfaces, add `TurnUsageDto? Usage = null` as the last parameter of `TurnDto`, and add `Usage` as the last optional parameter of `TurnCompletedEvent` and `TurnFailedEvent` in `RuntimeEvents.cs`. Add `[JsonDerivedType(typeof(TurnUsageEvent), "turn_usage")]` and the record:

```csharp
public sealed record TurnUsageEvent(
    string SessionId,
    string TurnId,
    TurnUsageDto Usage,
    DateTimeOffset Timestamp)
    : RuntimeEvent(SessionId, TurnId, Timestamp);
```

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj -c Release --filter "FullyQualifiedName~RuntimeEvents_SerializeUsageFields"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PocketPilot.Contracts/Models.cs src/PocketPilot.Contracts/RuntimeEvents.cs tests/PocketPilot.Runtime.Tests/ApprovalAndRuntimeTests.cs
git commit -m "feat: add token usage contracts and events"
```

---

### Task 2: Persist usage on turns with legacy-safe migration

**Files:**
- Modify: `src/PocketPilot.Runtime/Persistence/SqliteSessionStore.cs`
- Test: `tests/PocketPilot.Runtime.Tests/SqliteAndMigrationTests.cs`

**Interfaces:**
- Consumes: `TurnUsageDto`, `TurnDto` from Task 1.
- Produces:
  - `turns` columns: `input_tokens`, `output_tokens`, `cache_read_tokens`, `cache_write_tokens` (`INTEGER`), `cost_usd` (`REAL`), `model` (`TEXT`), `context_used_tokens`, `context_window_tokens` (`INTEGER`), `models_json` (`TEXT`).
  - `CompleteTurn(string turnId, TurnStatus status, string? assistantText, string? error, TurnUsageDto? usage = null)`
  - `ListTurns`/`ReadTurn` populate `TurnDto.Usage` (null when no usage columns are set).

- [ ] **Step 1: Write the failing tests**

Add to `SqliteAndMigrationTests`:

```csharp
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
```

Add `using Microsoft.Data.Sqlite;` only if needed; fully qualified names above avoid it.

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj -c Release --filter "FullyQualifiedName~CompleteTurn_PersistsUsage|FullyQualifiedName~TurnWithoutUsage|FullyQualifiedName~LegacyTurnsTable"`
Expected: FAIL — `CompleteTurn` has no usage parameter and usage columns do not exist.

- [ ] **Step 3: Implement schema migration and persistence**

In `InitializeSchema`, after the existing `sessions.permission_mode` migration, add:

```csharp
EnsureColumnExists(conn, "turns", "input_tokens", "INTEGER");
EnsureColumnExists(conn, "turns", "output_tokens", "INTEGER");
EnsureColumnExists(conn, "turns", "cache_read_tokens", "INTEGER");
EnsureColumnExists(conn, "turns", "cache_write_tokens", "INTEGER");
EnsureColumnExists(conn, "turns", "cost_usd", "REAL");
EnsureColumnExists(conn, "turns", "model", "TEXT");
EnsureColumnExists(conn, "turns", "context_used_tokens", "INTEGER");
EnsureColumnExists(conn, "turns", "context_window_tokens", "INTEGER");
EnsureColumnExists(conn, "turns", "models_json", "TEXT");
```

In `CompleteTurn`, accept `TurnUsageDto? usage = null` and update all usage columns in one `UPDATE`. When `usage is null`, write `DBNull.Value` for every usage column. Serialize models with a private `JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }`. Extend `ListTurns`'s SELECT and `ReadTurn`:

- Read usage columns by index 8..16; if all are NULL, set `Usage` to `null`.
- Otherwise construct `TurnUsageDto` with `GetInt64` (0 when NULL), nullable `GetDouble`→`(decimal?)` for `cost_usd`, nullable strings/ints, and `Models` deserialized from `models_json` (camelCase options; null when column NULL).

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj -c Release --filter "FullyQualifiedName~CompleteTurn_PersistsUsage|FullyQualifiedName~TurnWithoutUsage|FullyQualifiedName~LegacyTurnsTable"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PocketPilot.Runtime/Persistence/SqliteSessionStore.cs tests/PocketPilot.Runtime.Tests/SqliteAndMigrationTests.cs
git commit -m "feat: persist turn usage with legacy migration"
```

---

### Task 3: Store usage aggregation (session and workspace)

**Files:**
- Modify: `src/PocketPilot.Runtime/Persistence/SqliteSessionStore.cs`
- Test: `tests/PocketPilot.Runtime.Tests/SqliteAndMigrationTests.cs`

**Interfaces:**
- Consumes: usage columns from Task 2; `SessionUsageDto`, `WorkspaceUsageDto`, `ModelUsageTotalsDto`, `DailyUsageDto`, `UsageTotalsDto` from Task 1; existing `GetSession`, `EnsureWorkspace`, `CreateSession`.
- Produces:
  - `SessionUsageDto? GetSessionUsage(string sessionId)` — sums every turn with usage regardless of status; `ContextUsedTokens`/`ContextWindowTokens`/`Model` come from the latest turn (by `started_at`, tie-break rowid) that has usage. Returns null when the session does not exist.
  - `WorkspaceUsageDto? GetWorkspaceUsage(string workspaceId, int days = 14)` — clamps `days` to 1..90. All-time `Totals`, `Sessions` (only sessions with ≥1 usage turn, sorted by total tokens desc), `Models` (from `models_json` entries; fall back to the turn's `model`; use `"unknown"` if both are null; sorted by total tokens desc). `Daily` has exactly `days` entries, ascending oldest→newest, with zero totals for empty days, UTC date of `started_at` (`yyyy-MM-dd`). Returns null for an unknown workspace.
  - Cost rules: `CostUsd` is the sum of non-null turn/model costs, or null when none are present.

- [ ] **Step 1: Write the failing tests**

Add to `SqliteAndMigrationTests`:

```csharp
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
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj -c Release --filter "FullyQualifiedName~GetSessionUsage_|FullyQualifiedName~GetWorkspaceUsage_"`
Expected: FAIL — methods missing.

- [ ] **Step 3: Implement aggregation**

Add `GetSessionUsage` and `GetWorkspaceUsage` using locked connections. Implementation notes:

- `GetSessionUsage`: `GetSession(sessionId)` (exact id via existing lookup; if it returns a session by short id, use `session.Id`); SELECT turns for that session; reuse a private `ReadUsage`/aggregate helper; sum non-null cost, treat all-null as null; select latest usage turn by ordering `started_at DESC` in C# (parse ISO strings or add `rowid` tiebreak in SQL).
- `GetWorkspaceUsage`: query workspace by id (add private `FindWorkspaceById` or SELECT directly), sessions for workspace, turns joined to sessions in workspace (`SELECT t.*, s.provider FROM turns t JOIN sessions s ON s.id = t.session_id WHERE s.workspace_id = $ws`). Aggregate in C#, not SQL, so per-model JSON and null-cost rules are easy. Daily window: `DateOnly today = DateOnly.FromDateTime(DateTime.UtcNow); DateOnly start = today.AddDays(-(clampedDays - 1));` include turns with `startedAt.UtcDateTime.Date >= start` in `Daily`, bucket by `DateOnly.FromDateTime(startedAt.UtcDateTime).ToString("yyyy-MM-dd")`. Build `Daily` for each day from start to today.
- Per-model: when `Models` is non-empty, add each entry's tokens/cost (cost null-if-all-null per model) to `(entry.Model, provider)`; otherwise add the turn's totals to `(turn.Model ?? "unknown", provider)`. Per-turn `TurnCount` increments once per model bucket entry; for whole-workspace/ session totals, count turns once.
  - Note: for Claude turns whose `Models` has multiple entries, per-model turn counts may exceed the number of turns; that is acceptable (it counts contributions). Keep this behavior only in `Models` buckets.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj -c Release --filter "FullyQualifiedName~GetSessionUsage_|FullyQualifiedName~GetWorkspaceUsage_"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PocketPilot.Runtime/Persistence/SqliteSessionStore.cs tests/PocketPilot.Runtime.Tests/SqliteAndMigrationTests.cs
git commit -m "feat: aggregate session and workspace token usage"
```

---

### Task 4: Runtime captures usage and attaches it to terminal events

**Files:**
- Modify: `src/PocketPilot.Runtime/PocketPilotRuntime.cs`
- Test: `tests/PocketPilot.Runtime.Tests/ApprovalAndRuntimeTests.cs`

**Interfaces:**
- Consumes: `TurnUsageEvent`, `TurnUsageDto`, `CompleteTurn(..., usage)` from Tasks 1–2.
- Produces:
  - `LiveTurn.Usage` stores the latest `TurnUsageDto` published during the turn.
  - `TurnCompletedEvent.Usage` and `TurnFailedEvent.Usage` carry the latest usage on every terminal event in `ExecuteTurnAsync`.
  - Public runtime methods `Task<SessionUsageDto?> GetSessionUsageAsync(string sessionId, CancellationToken ct = default)` and `Task<WorkspaceUsageDto?> GetWorkspaceUsageAsync(string workspaceId, int days = 14, CancellationToken ct = default)` (used by IPC in Task 5).

- [ ] **Step 1: Write the failing tests**

Add fake providers and tests to `ApprovalAndRuntimeTests`:

```csharp
private sealed class UsageAgentProvider : IAgentProvider
{
    public string Name => "claude";
    public bool FailAfterUsage { get; init; }
    public async Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
    {
        sink.Publish(new TurnUsageEvent(context.Session.Id, context.TurnId,
            new TurnUsageDto(10, 2, 30, 0, 0.02m, "m1", 42, 200000), DateTimeOffset.UtcNow));
        sink.Publish(new TurnUsageEvent(context.Session.Id, context.TurnId,
            new TurnUsageDto(20, 4, 40, 0, 0.03m, "m1", 62, 200000), DateTimeOffset.UtcNow));
        await Task.Yield();
        if (FailAfterUsage) throw new InvalidOperationException("provider exploded");
        sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "ok", DateTimeOffset.UtcNow));
    }
    public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default) => Task.CompletedTask;
    public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);
    public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default)
        => Task.FromResult<SavedSessionInfoDto?>(null);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

[Fact]
public async Task Runtime_PersistsLatestUsageAndIncludesItOnCompletedEvent()
{
    AppConfig config = new() { AllowedRoots = [_tempDir], DataDir = _tempDir };
    using SqliteSessionStore store = new(config.DataDir);
    RuntimeEventBus bus = new();
    ApprovalManager approvals = new(store, bus, 30);
    await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new UsageAgentProvider()]);
    SessionDto session = await runtime.CreateSessionAsync(new CreateSessionRequest("claude", _projectDir));

    using CancellationTokenSource cts = new(TimeSpan.FromSeconds(5));
    TaskCompletionSource<TurnCompletedEvent> done = new();
    Task sub = Task.Run(async () =>
    {
        await foreach (RuntimeEvent ev in runtime.SubscribeEventsAsync(session.Id, cts.Token))
        {
            if (ev is TurnCompletedEvent c) { done.TrySetResult(c); break; }
        }
    });

    TurnDto turn = await runtime.StartTurnAsync(new StartTurnRequest(session.Id, "hi"));
    TurnCompletedEvent completed = await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
    await sub;

    Assert.NotNull(completed.Usage);
    Assert.Equal(20, completed.Usage!.InputTokens);
    Assert.Equal(62, completed.Usage.ContextUsedTokens);

    TurnDto stored = Assert.Single(await runtime.ListTurnsAsync(session.Id));
    Assert.Equal(0.03m, stored.Usage!.CostUsd);
    SessionUsageDto? sessionUsage = await runtime.GetSessionUsageAsync(session.Id);
    Assert.Equal(20, sessionUsage!.Totals.InputTokens);
    WorkspaceDto ws = store.ListWorkspaces().Single();
    WorkspaceUsageDto? wsUsage = await runtime.GetWorkspaceUsageAsync(ws.Id);
    Assert.Equal(1, wsUsage!.Totals.TurnCount);
}

[Fact]
public async Task Runtime_PersistsUsageForFailedTurnAndCarriesItOnFailedEvent()
{
    AppConfig config = new() { AllowedRoots = [_tempDir], DataDir = _tempDir };
    using SqliteSessionStore store = new(config.DataDir);
    RuntimeEventBus bus = new();
    ApprovalManager approvals = new(store, bus, 30);
    await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new UsageAgentProvider { FailAfterUsage = true }]);
    SessionDto session = await runtime.CreateSessionAsync(new CreateSessionRequest("claude", _projectDir));

    using CancellationTokenSource cts = new(TimeSpan.FromSeconds(5));
    TaskCompletionSource<TurnFailedEvent> failed = new();
    Task sub = Task.Run(async () =>
    {
        await foreach (RuntimeEvent ev in runtime.SubscribeEventsAsync(session.Id, cts.Token))
        {
            if (ev is TurnFailedEvent f) { failed.TrySetResult(f); break; }
        }
    });

    await runtime.StartTurnAsync(new StartTurnRequest(session.Id, "hi"));
    TurnFailedEvent failEvent = await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    await sub;

    Assert.NotNull(failEvent.Usage);
    Assert.Equal(20, failEvent.Usage!.InputTokens);
    TurnDto stored = Assert.Single(await runtime.ListTurnsAsync(session.Id));
    Assert.Equal(20, stored.Usage!.InputTokens);
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj -c Release --filter "FullyQualifiedName~Runtime_PersistsLatestUsage|FullyQualifiedName~Runtime_PersistsUsageForFailedTurn"`
Expected: FAIL — usage is dropped and `GetSessionUsageAsync`/`GetWorkspaceUsageAsync` are missing.

- [ ] **Step 3: Implement runtime capture**

- Add `public TurnUsageDto? Usage { get; set; }` to `LiveTurn`.
- In `TurnEventCollector.Publish`, add `if (runtimeEvent is TurnUsageEvent usageEvent) liveTurn.Usage = usageEvent.Usage;` before `bus.Publish`.
- In `ExecuteTurnAsync` finally: call `_store.CompleteTurn(liveTurn.TurnId, finalStatus, assistantText, failureReason, liveTurn.Usage);`, pass `Usage: liveTurn.Usage` to the `TurnCompletedEvent` and the interrupted `TurnFailedEvent`. Also add `Usage: liveTurn.Usage` to the `TurnFailedEvent` in the `catch (OperationCanceledException)` and `catch (Exception)` blocks.
- Add the two public methods delegating to `_store.GetSessionUsage` / `_store.GetWorkspaceUsage`. `GetWorkspaceUsageAsync` returns null when workspace is unknown (IPC maps null to an error in Task 5); events may fire before store write completes? `CompleteTurn` happens before event publish, so fine.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj -c Release --filter "FullyQualifiedName~Runtime_PersistsLatestUsage|FullyQualifiedName~Runtime_PersistsUsageForFailedTurn"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PocketPilot.Runtime/PocketPilotRuntime.cs tests/PocketPilot.Runtime.Tests/ApprovalAndRuntimeTests.cs
git commit -m "feat: capture turn usage in runtime and emit on terminal events"
```

---

### Task 5: IPC methods `usage.session` and `usage.workspace`

**Files:**
- Modify: `src/PocketPilot.Runtime/Ipc/IpcJson.cs`
- Modify: `src/PocketPilot.Runtime/Ipc/RuntimeIpcServer.cs`
- Modify: `src/PocketPilot.Runtime/Ipc/RuntimeIpcClient.cs`
- Modify: `src/PocketPilot.Contracts/IRuntimeClient.cs`
- Test: `tests/PocketPilot.Runtime.Tests/RuntimeIpcTests.cs`

**Interfaces:**
- Consumes: `GetSessionUsageAsync`, `GetWorkspaceUsageAsync` from Task 4.
- Produces:
  - `IpcJson.UsageSession = "usage.session"`, `IpcJson.UsageWorkspace = "usage.workspace"`.
  - `Task<SessionUsageDto?> GetSessionUsageAsync(string sessionId, CancellationToken ct = default)` on `IRuntimeClient`/`RuntimeIpcClient`.
  - `Task<WorkspaceUsageDto?> GetWorkspaceUsageAsync(string workspaceId, int days = 14, CancellationToken ct = default)` on `IRuntimeClient`/`RuntimeIpcClient`.
  - Server error for unknown workspace: throw `InvalidOperationException("Unknown workspace.")` (handled as JSON-RPC error).

- [ ] **Step 1: Write the failing test**

Add a provider + test to `RuntimeIpcTests` (reusing the existing server/client test setup):

```csharp
private sealed class UsageReportingProvider : IAgentProvider
{
    public string Name => "claude";
    public Task RunTurnAsync(ProviderTurnContext context, ITurnEventSink sink, CancellationToken ct)
    {
        sink.Publish(new TurnUsageEvent(context.Session.Id, context.TurnId,
            new TurnUsageDto(100, 20, 50, 0, 0.25m, "m1", 170, 200000), DateTimeOffset.UtcNow));
        sink.Publish(new TextDeltaEvent(context.Session.Id, context.TurnId, "done", DateTimeOffset.UtcNow));
        return Task.CompletedTask;
    }
    public Task InterruptAsync(SessionDto session, string? providerTurnId, CancellationToken ct = default) => Task.CompletedTask;
    public Task<IReadOnlyList<SavedSessionInfoDto>> ListSavedSessionsAsync(int limit = 10, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<SavedSessionInfoDto>>([]);
    public Task<SavedSessionInfoDto?> FindSavedSessionAsync(string engineSessionId, CancellationToken ct = default)
        => Task.FromResult<SavedSessionInfoDto?>(null);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

[Fact]
public async Task IpcClientAndServer_RoundTripsUsageSessionAndWorkspace()
{
    string endpoint = OperatingSystem.IsWindows()
        ? "pocketpilot-usage-test-" + Guid.NewGuid().ToString("N")
        : Path.Combine(_tempDir, "usage.sock");
    AppConfig config = new() { AllowedRoots = [_tempDir], DataDir = _tempDir, IpcEndpoint = endpoint };
    using SqliteSessionStore store = new SqliteSessionStore(_tempDir);
    RuntimeEventBus bus = new();
    ApprovalManager approvals = new(store, bus, 30);
    await using PocketPilotRuntime runtime = new(config, store, bus, approvals, [new UsageReportingProvider()]);
    await using RuntimeIpcServer server = new(runtime, endpoint);
    await server.StartAsync();
    await using RuntimeIpcClient client = new RuntimeIpcClient(endpoint);

    SessionDto session = await client.CreateSessionAsync(new CreateSessionRequest("claude", _projectDir));
    using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
    TaskCompletionSource<TurnCompletedEvent> done = new();
    Task sub = Task.Run(async () =>
    {
        await foreach (RuntimeEvent ev in client.SubscribeEventsAsync(session.Id, cts.Token))
            if (ev is TurnCompletedEvent c) { done.TrySetResult(c); break; }
    });
    await client.StartTurnAsync(new StartTurnRequest(session.Id, "hi"));
    TurnCompletedEvent completed = await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
    await sub;

    Assert.Equal(100, completed.Usage!.InputTokens);
    SessionUsageDto? sessionUsage = await client.GetSessionUsageAsync(session.Id);
    Assert.Equal(20, sessionUsage!.Totals.OutputTokens);
    WorkspaceDto ws = (await client.ListWorkspacesAsync()).Single();
    WorkspaceUsageDto? wsUsage = await client.GetWorkspaceUsageAsync(ws.Id, 7);
    Assert.Equal(7, wsUsage!.Days);
    Assert.Equal(0.25m, wsUsage.Totals.CostUsd);
    Assert.Null(await client.GetSessionUsageAsync("does-not-exist"));
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj -c Release --filter "FullyQualifiedName~IpcClientAndServer_RoundTripsUsage"`
Expected: FAIL — IPC methods and client methods missing.

- [ ] **Step 3: Implement IPC surface**

- `IpcJson`: add the two constants.
- `RuntimeIpcServer` switch: handle both; parse optional `days` (default 14) as in `TurnsList`; for `usage.workspace`, if `runtime.GetWorkspaceUsageAsync(...)` returns null throw `InvalidOperationException("Unknown workspace.")`.
- `IRuntimeClient` and `RuntimeIpcClient`: add methods calling `CallAsync<SessionUsageDto?>(IpcJson.UsageSession, new { sessionId }, ct)` and `CallAsync<WorkspaceUsageDto?>(IpcJson.UsageWorkspace, new { workspaceId, days }, ct)`. Check how nullable results are handled by existing `CallAsync` (used by `GetSessionAsync`); reuse that pattern.

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj -c Release --filter "FullyQualifiedName~IpcClientAndServer_RoundTripsUsage"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PocketPilot.Runtime/Ipc/IpcJson.cs src/PocketPilot.Runtime/Ipc/RuntimeIpcServer.cs src/PocketPilot.Runtime/Ipc/RuntimeIpcClient.cs src/PocketPilot.Contracts/IRuntimeClient.cs tests/PocketPilot.Runtime.Tests/RuntimeIpcTests.cs
git commit -m "feat: expose session and workspace usage over IPC"
```

---

### Task 6: Claude provider usage parsing

**Files:**
- Create: `src/PocketPilot.Providers.Claude/ClaudeUsageAccumulator.cs`
- Modify: `src/PocketPilot.Providers.Claude/ClaudeProvider.cs`
- Test: `tests/PocketPilot.Runtime.Tests/ClaudeUsageTests.cs`
- Modify: `tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj` (add ProjectReference to `PocketPilot.Providers.Claude`)

**Interfaces:**
- Consumes: `TurnUsageDto`, `ModelUsageDto`, `TurnUsageEvent`, existing `ProcessStartInfo` stream loop.
- Produces:
  - `public sealed class ClaudeUsageAccumulator`
    - `public TurnUsageDto? Latest { get; }`
    - `public TurnUsageDto? ObserveAssistant(JsonElement root)` — reads `message.usage` (`input_tokens`, `output_tokens`, `cache_read_input_tokens`, `cache_creation_input_tokens`) and `message.model`; accumulates prompt-side tokens and remembers the latest context used; returns snapshot.
    - `public TurnUsageDto? ObserveResult(JsonElement root)` — authoritative result snapshot.
    - Rules: result `modelUsage` (camelCase keys: `inputTokens`, `outputTokens`, `cacheReadInputTokens`, `cacheCreationInputTokens`, `costUSD`, `contextWindow`) is summed for totals; primary model = entry with largest `inputTokens`; empty/null values ignored; `total_cost_usd` preferred for cost, else sum `costUSD`; fallback flat `usage` when `modelUsage` absent; `ObserveAssistant` context used = `input_tokens + cache_read_input_tokens + cache_creation_input_tokens`; `ObserveResult` context used = remembered assistant value else result flat usage prompt-side; returns null when no usage data present. Never throws on malformed JSON shapes.

- [ ] **Step 1: Write the failing tests**

Create `tests/PocketPilot.Runtime.Tests/ClaudeUsageTests.cs`:

```csharp
using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Providers.Claude;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class ClaudeUsageTests
{
    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement.Clone();

    [Fact]
    public void ObserveResult_ParsesFlatUsageAndCost()
    {
        ClaudeUsageAccumulator acc = new();
        TurnUsageDto? usage = acc.ObserveResult(Json("""
        {"type":"result","total_cost_usd":0.42,
         "usage":{"input_tokens":1200,"output_tokens":300,
                  "cache_read_input_tokens":4000,"cache_creation_input_tokens":50}}
        """));
        Assert.NotNull(usage);
        Assert.Equal(1200, usage!.InputTokens);
        Assert.Equal(300, usage.OutputTokens);
        Assert.Equal(4000, usage.CacheReadTokens);
        Assert.Equal(50, usage.CacheWriteTokens);
        Assert.Equal(0.42m, usage.CostUsd);
        Assert.Equal(5250, usage.ContextUsedTokens);
        Assert.Null(usage.ContextWindowTokens);
    }

    [Fact]
    public void ObserveResult_SumsModelUsageAndPicksLargestInputModelForContext()
    {
        ClaudeUsageAccumulator acc = new();
        TurnUsageDto? usage = acc.ObserveResult(Json("""
        {"type":"result","total_cost_usd":0.30,
         "modelUsage":{
           "claude-haiku-5-5":{"inputTokens":900,"outputTokens":50,"cacheReadInputTokens":0,"cacheCreationInputTokens":0,"costUSD":0.10,"contextWindow":200000},
           "claude-opus-5-5":{"inputTokens":100,"outputTokens":200,"cacheReadInputTokens":500,"cacheCreationInputTokens":10,"costUSD":0.20,"contextWindow":1000000}}}
        """));
        Assert.NotNull(usage);
        Assert.Equal(1000, usage!.InputTokens);
        Assert.Equal(250, usage.OutputTokens);
        Assert.Equal(500, usage.CacheReadTokens);
        Assert.Equal(10, usage.CacheWriteTokens);
        Assert.Equal(0.30m, usage.CostUsd);
        Assert.Equal("claude-haiku-5-5", usage.Model);
        Assert.Equal(200000, usage.ContextWindowTokens);
        Assert.Equal(2, usage.Models!.Count);
    }

    [Fact]
    public void ObserveAssistant_ProvidesLiveContextUsedAndResultPrefersIt()
    {
        ClaudeUsageAccumulator acc = new();
        TurnUsageDto? live = acc.ObserveAssistant(Json("""
        {"type":"assistant","message":{"model":"claude-opus-5-5",
         "usage":{"input_tokens":10,"output_tokens":5,"cache_read_input_tokens":90,"cache_creation_input_tokens":0}}}
        """));
        Assert.NotNull(live);
        Assert.Equal(100, live!.ContextUsedTokens);

        TurnUsageDto? final = acc.ObserveResult(Json("""
        {"type":"result","modelUsage":{
           "claude-opus-5-5":{"inputTokens":10,"outputTokens":5,"cacheReadInputTokens":90,"cacheCreationInputTokens":0,"costUSD":0.01,"contextWindow":200000}}}
        """));
        Assert.Equal(100, final!.ContextUsedTokens);
        Assert.Equal("claude-opus-5-5", final.Model);
        Assert.Equal(200000, final.ContextWindowTokens);
    }

    [Fact]
    public void MalformedOrMissingUsage_ReturnsNullWithoutThrowing()
    {
        ClaudeUsageAccumulator acc = new();
        Assert.Null(acc.ObserveResult(Json("""{"type":"result","usage":"nope","modelUsage":42}""")));
        Assert.Null(acc.ObserveAssistant(Json("""{"type":"assistant","message":{}}""")));
        Assert.Null(acc.ObserveResult(Json("""{"type":"result"}""")));
    }
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj -c Release --filter "FullyQualifiedName~ClaudeUsageTests"`
Expected: FAIL — `ClaudeUsageAccumulator` does not exist.

- [ ] **Step 3: Implement accumulator and wire provider**

- Implement `ClaudeUsageAccumulator` per Interfaces using defensive `JsonElement` helpers (`ValueKind == Object/Number/String`), `TryGetInt64`, `TryGetDecimal`.
- In `ClaudeProvider.RunTurnAsync`, create `ClaudeUsageAccumulator usageAcc = new();` and `bool finalUsagePublished = false;` before the read loop. In the `type == "assistant"` branch after `ProcessAssistant`, call `if (usageAcc.ObserveAssistant(root) is { } live) sink.Publish(new TurnUsageEvent(context.Session.Id, context.TurnId, live, DateTimeOffset.UtcNow));`. In the `type == "result"` branch, call `if (usageAcc.ObserveResult(root) is { } final)` and publish `TurnUsageEvent` (set `finalUsagePublished = true`) before the error/text handling. On the stop path (`ct.IsCancellationRequested || context.IsStopRequested()`) and non-zero exit error path, if `usageAcc.Latest is { } latest && !finalUsagePublished`, publish a final `TurnUsageEvent`. Never let parser exceptions escape (parser itself is defensive).
- Add the `PocketPilot.Providers.Claude` ProjectReference to the test csproj.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj -c Release --filter "FullyQualifiedName~ClaudeUsageTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PocketPilot.Providers.Claude/ClaudeUsageAccumulator.cs src/PocketPilot.Providers.Claude/ClaudeProvider.cs tests/PocketPilot.Runtime.Tests/ClaudeUsageTests.cs tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj
git commit -m "feat: parse Claude token usage from stream events"
```

---

### Task 7: Codex provider usage tracking

**Files:**
- Create: `src/PocketPilot.Providers.Codex/CodexUsageTracker.cs`
- Modify: `src/PocketPilot.Providers.Codex/CodexProvider.cs`
- Test: `tests/PocketPilot.Runtime.Tests/CodexUsageTests.cs`
- Modify: `tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj` (add ProjectReference to `PocketPilot.Providers.Codex`)

**Interfaces:**
- Consumes: `TurnUsageDto`, `TurnUsageEvent`; `config.CodexModel` on `AppConfig`.
- Produces:
  - `public sealed class CodexUsageTracker`
    - `public TurnUsageDto? Latest { get; }`
    - `public TurnUsageDto? Observe(JsonElement notificationParams, string? model)` — accepts both shapes:
      1. `{ "threadId": "...", "tokenUsage": { "total": { inputTokens, cachedInputTokens, outputTokens, reasoningOutputTokens }, "last": {...}, "modelContextWindow": 200000 } }` (also allow `tokenUsage` missing → treat params itself as the token-usage object).
      2. Legacy `{ "info": { "total_token_usage": { input_tokens, cached_input_tokens, output_tokens, reasoning_output_tokens }, "last_token_usage": {...}, "model_context_window": 200000 } }`.
    - Per-turn delta: keep previous cumulative `total`; new turn usage accumulates `(new - prev)` for input/cached/output/reasoning (clamped ≥0). Normalize uncached input = rawInput - cachedInput (clamped ≥0); cache read = cached input; cache write = 0; output = `Math.Max(outputTokens, reasoningOutputTokens)`; context used = `last` prompt-side (`input + cached_input` when last present, else delta prompt-side); context window from `modelContextWindow`/`model_context_window`; model = `model` argument; cost = null. Returns null when no numeric usage fields exist; never throws.
- Provider wiring: `ActiveTurn` holds `CodexUsageTracker UsageTracker`. `OnNotification` adds cases `"thread/tokenUsage/updated"` and `"token_count"` → `HandleTokenUsage(p)`. Handler resolves the `ActiveTurn` by `threadId`, falling back to the single active turn when `threadId` is absent (legacy notifications); if found, publishes `TurnUsageEvent(active.Context.Session.Id, active.Context.TurnId, usage, DateTimeOffset.UtcNow)` when `Observe` returns non-null.

- [ ] **Step 1: Write the failing tests**

Create `tests/PocketPilot.Runtime.Tests/CodexUsageTests.cs`:

```csharp
using System.Text.Json;
using PocketPilot.Contracts;
using PocketPilot.Providers.Codex;
using Xunit;

namespace PocketPilot.Runtime.Tests;

public sealed class CodexUsageTests
{
    private static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement.Clone();

    [Fact]
    public void Observe_AccumulatesDeltasAcrossNotificationsAndNormalizesCachedInput()
    {
        CodexUsageTracker tracker = new();
        TurnUsageDto? first = tracker.Observe(Json("""
        {"threadId":"t","tokenUsage":{
          "total":{"inputTokens":1000,"cachedInputTokens":400,"outputTokens":100,"reasoningOutputTokens":20},
          "last":{"inputTokens":1000,"cachedInputTokens":400,"outputTokens":100,"reasoningOutputTokens":20},
          "modelContextWindow":128000}}
        """), "gpt-5-codex");
        Assert.NotNull(first);
        Assert.Equal(600, first!.InputTokens);
        Assert.Equal(400, first.CacheReadTokens);
        Assert.Equal(100, first.OutputTokens);
        Assert.Equal(1200, first.ContextUsedTokens);
        Assert.Equal(128000, first.ContextWindowTokens);
        Assert.Null(first.CostUsd);

        TurnUsageDto? second = tracker.Observe(Json("""
        {"threadId":"t","tokenUsage":{
          "total":{"inputTokens":1500,"cachedInputTokens":600,"outputTokens":250,"reasoningOutputTokens":50},
          "last":{"inputTokens":500,"cachedInputTokens":200,"outputTokens":150,"reasoningOutputTokens":30},
          "modelContextWindow":128000}}
        """), "gpt-5-codex");
        Assert.Equal(900, second!.InputTokens);
        Assert.Equal(600, second.CacheReadTokens);
        Assert.Equal(250, second.OutputTokens);
        Assert.Equal(750, second.ContextUsedTokens);
        Assert.Equal("gpt-5-codex", second.Model);
    }

    [Fact]
    public void Observe_SupportsLegacyTokenCountShape()
    {
        CodexUsageTracker tracker = new();
        TurnUsageDto? usage = tracker.Observe(Json("""
        {"info":{
          "total_token_usage":{"input_tokens":500,"cached_input_tokens":100,"output_tokens":40,"reasoning_output_tokens":10},
          "last_token_usage":{"input_tokens":500,"cached_input_tokens":100,"output_tokens":40,"reasoning_output_tokens":10},
          "model_context_window":256000}}
        """), null);
        Assert.NotNull(usage);
        Assert.Equal(400, usage!.InputTokens);
        Assert.Equal(100, usage.CacheReadTokens);
        Assert.Equal(40, usage.OutputTokens);
        Assert.Equal(600, usage.ContextUsedTokens);
        Assert.Equal(256000, usage.ContextWindowTokens);
    }

    [Fact]
    public void Observe_MalformedOrEmpty_ReturnsNull()
    {
        CodexUsageTracker tracker = new();
        Assert.Null(tracker.Observe(Json("{}"), "m"));
        Assert.Null(tracker.Observe(Json("""{"tokenUsage":{}}"""), "m"));
        Assert.Null(tracker.Observe(Json("""{"tokenUsage":{"total":{"inputTokens":"x"}}}"""), "m"));
    }
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj -c Release --filter "FullyQualifiedName~CodexUsageTests"`
Expected: FAIL — `CodexUsageTracker` does not exist.

- [ ] **Step 3: Implement tracker and wire provider**

- Implement `CodexUsageTracker` per Interfaces. For delta computation track `_hasTotal` and previous cumulative raw values; on each observation add `max(0, current - prev)` to turn accumulators; update prev. If a notification has only `last` and no `total`, treat `last` as this request and add its values to turn accumulators (do not subtract).
- Wire `ActiveTurn.UsageTracker`, add notification cases and `HandleTokenUsage(JsonElement p)` in `CodexProvider`, and resolve the active turn:
  - `string? threadId = Str(p, "threadId")`; if non-null use `_active.TryGetValue`; else if `_active.Count == 1` use its value.
- Add the `PocketPilot.Providers.Codex` ProjectReference to the test csproj.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj -c Release --filter "FullyQualifiedName~CodexUsageTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PocketPilot.Providers.Codex/CodexUsageTracker.cs src/PocketPilot.Providers.Codex/CodexProvider.cs tests/PocketPilot.Runtime.Tests/CodexUsageTests.cs tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj
git commit -m "feat: parse Codex token usage notifications"
```

---

### Task 8: ACP best-effort usage parsing

**Files:**
- Create: `src/PocketPilot.Providers.Acp/AcpUsageParser.cs`
- Modify: `src/PocketPilot.Providers.Acp/AcpProvider.cs`
- Test: `tests/PocketPilot.Runtime.Tests/AcpProviderTests.cs`

**Interfaces:**
- Consumes: `TurnUsageDto`, `TurnUsageEvent`.
- Produces:
  - `public static class AcpUsageParser`
    - `public static TurnUsageDto? TryParse(JsonElement update)` — handles `sessionUpdate`/`type` equal to `"usage_update"` or `"usage"`. Reads optional `used`→`ContextUsedTokens`, `size`/`contextWindow`→`ContextWindowTokens`, `inputTokens`/`input_tokens`, `outputTokens`/`output_tokens`, `cacheReadTokens`/`cache_read_input_tokens`, `cacheWriteTokens`/`cache_creation_input_tokens`, `costUsd`/`cost_usd`, `model`. Returns null when no recognized numeric/string field is present; never throws.
- In `AcpProvider.EmitSessionUpdate`, add an `else if (kind is "usage_update" or "usage")` branch: if `AcpUsageParser.TryParse(update)` is non-null, publish `TurnUsageEvent(context.Session.Id, context.TurnId, usage, now)`.

- [ ] **Step 1: Write the failing test**

Add parser tests to `AcpProviderTests` (add `using System.Text.Json;` if not already present; the file already imports `PocketPilot.Providers.Acp`):

```csharp
[Fact]
public void AcpUsageParser_MapsUsageUpdateFields()
{
    JsonElement update = JsonDocument.Parse("""
    {"sessionUpdate":"usage_update","used":1200,"size":200000,
     "inputTokens":10,"outputTokens":5,"model":"acp-model"}
    """).RootElement.Clone();
    TurnUsageDto? usage = AcpUsageParser.TryParse(update);
    Assert.NotNull(usage);
    Assert.Equal(1200, usage!.ContextUsedTokens);
    Assert.Equal(200000, usage.ContextWindowTokens);
    Assert.Equal(10, usage.InputTokens);
    Assert.Equal(5, usage.OutputTokens);
    Assert.Equal("acp-model", usage.Model);
    Assert.Null(usage.CostUsd);
}

[Fact]
public void AcpUsageParser_IgnoresUnrelatedOrMalformedUpdates()
{
    Assert.Null(AcpUsageParser.TryParse(
        JsonDocument.Parse("""{"sessionUpdate":"agent_message_chunk","used":"x"}""").RootElement.Clone()));
    Assert.Null(AcpUsageParser.TryParse(
        JsonDocument.Parse("""{"sessionUpdate":"usage_update"}""").RootElement.Clone()));
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj -c Release --filter "FullyQualifiedName~AcpUsageParser_"`
Expected: FAIL — `AcpUsageParser` does not exist.

- [ ] **Step 3: Implement parser and wiring**

Create `AcpUsageParser` per Interfaces and add the branch in `EmitSessionUpdate`. No new project reference needed (Acp is already referenced via Antigravity; add an explicit reference if the compiler requires it).

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj -c Release --filter "FullyQualifiedName~AcpUsageParser_"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PocketPilot.Providers.Acp/AcpUsageParser.cs src/PocketPilot.Providers.Acp/AcpProvider.cs tests/PocketPilot.Runtime.Tests/AcpProviderTests.cs
git commit -m "feat: parse ACP usage updates best-effort"
```

---

### Task 9: Desktop types, formatting helpers, and store wiring

**Files:**
- Modify: `apps/desktop/src/types.ts`
- Create: `apps/desktop/src/utils/usage.ts`
- Modify: `apps/desktop/src/store/useRuntimeStore.ts`

**Interfaces:**
- Consumes: IPC methods `usage.session`, `usage.workspace`; runtime event `turn_usage`, `usage` fields on `turn_completed`/`turn_failed`.
- Produces:
  - TS interfaces matching Contract DTOs (`ModelUsageDto`, `TurnUsageDto`, `UsageTotalsDto`, `SessionUsageDto`, `ModelUsageTotalsDto`, `DailyUsageDto`, `WorkspaceUsageDto`); `TurnDto.usage?: TurnUsageDto | null`; `RuntimeEvent` variants `turn_usage` and optional `usage` on `turn_completed`/`turn_failed`.
  - `utils/usage.ts`: `formatTokens(n: number): string`, `formatCost(usd: number | null | undefined): string | null`, `totalPromptTokens(t: UsageTotalsDto): number`, `cacheHitPercent(t: UsageTotalsDto): number`, `contextPercent(used: number, window: number): number`.
  - Store state: `sessionUsage: SessionUsageDto | null`, `workspaceUsage: WorkspaceUsageDto | null`, `liveUsageByTurn: Record<string, TurnUsageDto>`, `usageLoading: boolean`, `usageError: string | null`, `usageWorkspaceId: string | null`.
  - Store actions: `loadSessionUsage(sessionId: string): Promise<void>`, `loadWorkspaceUsage(workspaceId: string, days?: number): Promise<void>`, `setUsageWorkspaceId(workspaceId: string | null): void`.
  - Behavior: `refreshAll` and `selectSession` call `loadSessionUsage` for the active session; `turn_usage` stores `liveUsageByTurn[turnId]`; `turn_completed`/`turn_failed` copy `ev.usage ?? existing.usage` onto the turn, delete the live entry, then refresh session usage (if that session is active) and workspace usage (if `usageWorkspaceId` is set).

- [ ] **Step 1: Add TS types and helper functions**

Mirror the DTO field names in camelCase (`inputTokens`, `outputTokens`, `cacheReadTokens`, `cacheWriteTokens`, `costUsd`, `model`, `contextUsedTokens`, `contextWindowTokens`, `models`, `turnCount`, `sessionId`, `sessionLabel`, `provider`, `workspaceId`, `days`, `sessions`, `daily`, `date`). Helper rules:
- `formatTokens`: `< 1000` → integer string; `< 1_000_000` → `(n/1000)` with 1 decimal, trailing `.0` stripped, suffix `k`; else `(n/1_000_000)` with 2 decimals, trailing zeros stripped, suffix `M`.
- `formatCost`: null/undefined → null; `0` → `$0.00`; `< 0.01` → `<$0.01`; else `$${usd.toFixed(2)}`.
- `totalPromptTokens` = input + cacheRead + cacheWrite.
- `cacheHitPercent` = cacheRead / totalPromptTokens * 100, 0 when denominator is 0.
- `contextPercent` = clamp(used / window * 100, 0, 100), 0 when window <= 0.

- [ ] **Step 2: Wire store state and events**

Add the state/actions and event cases as listed in Interfaces. On `turn_completed`/`turn_failed`, merge `usage: ev.usage ?? t.usage` on the matching turn; on `turn_started`, delete `liveUsageByTurn[ev.turnId]`. `loadSessionUsage` sets `sessionUsage` only if the loaded session is still the active one (guard against stale responses); `loadWorkspaceUsage` sets `usageLoading`, clears `usageError` on success, and stores the error message in `usageError` on failure without touching `errorBanner`.

- [ ] **Step 3: Verify typecheck passes**

Run: `cd apps/desktop && npm.cmd run typecheck`
Expected: PASS with zero errors.

- [ ] **Step 4: Commit**

```bash
git add apps/desktop/src/types.ts apps/desktop/src/utils/usage.ts apps/desktop/src/store/useRuntimeStore.ts
git commit -m "feat: add usage types, helpers, and desktop store wiring"
```

---

### Task 10: Chat usage strip and per-turn footer

**Files:**
- Create: `apps/desktop/src/components/UsageStrip.tsx`
- Modify: `apps/desktop/src/components/ChatPane.tsx`

**Interfaces:**
- Consumes: `sessionUsage`, `liveUsageByTurn`, `turns` (with `turn.usage`), `utils/usage.ts` helpers from Task 9.
- Produces:
  - `UsageStrip({ sessionUsage, liveUsage }: { sessionUsage: SessionUsageDto | null; liveUsage: TurnUsageDto | null })` — renders nothing when both are null; single-line strip with context gauge, tokens in/out, cache share, and estimated cost as specified below.
  - ChatPane renders `<UsageStrip />` immediately above the composer `<form>` and a per-turn footer after the status blocks for each terminal turn with usage.

- [ ] **Step 1: Create `UsageStrip`**

Render behavior:
- Context: prefer `liveUsage` context fields when present, else `sessionUsage` fields. Show `{formatTokens(used)}/{formatTokens(window)} ({contextPercent(used, window).toFixed(0)}%)` plus a thin progress bar (`h-1` track + fill width `%`) only when both values are non-null and `window > 0`.
- Totals: start from persisted `sessionUsage.totals` (or zero totals when null) and add the live turn snapshot's tokens (live snapshot is cumulative for the running turn and not yet persisted). Live cost added when non-null using the null-aware sum rule (both null → null; one present → that value; both present → sum). Show `{formatTokens(in)} in · {formatTokens(out)} out`; if cacheRead > 0 show `{formatTokens(cacheRead)} cached`; if cost non-null show `{formatCost(cost)} est.`. While an active turn is running with no persisted usage yet, the strip still renders from the live snapshot alone.
- Styling: `border-t border-zinc-800 bg-zinc-950/80 px-4 py-1.5 text-[11px] text-zinc-400 flex flex-wrap items-center gap-x-3 gap-y-1`; uses existing zinc/indigo Tailwind tokens, no new colors.

- [ ] **Step 2: Add per-turn footer in `ChatPane`**

For each turn where `turn.status !== 'Running' && turn.usage`, render under the turn's status blocks:

```tsx
<div className="flex flex-wrap items-center gap-x-2 text-[11px] text-zinc-500 px-1">
  <span>{formatTokens(turn.usage.inputTokens)} in</span>
  <span>· {formatTokens(turn.usage.outputTokens)} out</span>
  {turn.usage.cacheReadTokens > 0 && <span>· {formatTokens(turn.usage.cacheReadTokens)} cached</span>}
  {formatCost(turn.usage.costUsd) && <span>· {formatCost(turn.usage.costUsd)}</span>}
</div>
```

Pull `sessionUsage`, `liveUsageByTurn`, `loadSessionUsage` from the store; compute `liveUsage` as the `liveUsageByTurn` entry of the currently running turn for this session (undefined otherwise). Render `<UsageStrip sessionUsage={sessionUsage} liveUsage={liveUsage ?? null} />` just before the `<form>`.

- [ ] **Step 3: Verify typecheck and build**

Run: `cd apps/desktop && npm.cmd run typecheck && npm.cmd run build`
Expected: PASS with zero errors/warnings.

- [ ] **Step 4: Commit**

```bash
git add apps/desktop/src/components/UsageStrip.tsx apps/desktop/src/components/ChatPane.tsx
git commit -m "feat: show session usage strip and per-turn token footer in chat"
```

---

### Task 11: Workspace Usage dashboard tab

**Files:**
- Create: `apps/desktop/src/components/UsagePane.tsx`
- Modify: `apps/desktop/src/App.tsx`
- Modify: `apps/desktop/src/components/Sidebar.tsx`
- Modify: `apps/desktop/src/store/useRuntimeStore.ts` (`CenterTab` union)

**Interfaces:**
- Consumes: `WorkspaceUsageDto`, `workspaces`, `sessions`, `activeSessionId`, `sessionUsage`, `workspaceUsage`, `usageWorkspaceId`, `usageLoading`, `usageError`, `loadWorkspaceUsage`, `setUsageWorkspaceId`, `utils/usage.ts` from Task 9.
- Produces:
  - `CenterTab` includes `'usage'`.
  - `UsagePane` component rendered when `activeTab === 'usage'`; top-nav button labeled `Usage` with `BarChart3` icon next to Diff; sidebar button labeled `Usage` with `BarChart3` icon in the bottom navigation group.

- [ ] **Step 1: Implement `UsagePane`**

- Derive target workspace id: `usageWorkspaceId ?? activeSession?.workspaceId ?? workspaces[0]?.id ?? null`. On change of that id, call `loadWorkspaceUsage(id)` and keep `usageWorkspaceId` in sync when derived. A workspace `<select>` appears when `workspaces.length > 1` (changing it calls `setUsageWorkspaceId` then `loadWorkspaceUsage`); when one workspace, show its name as a heading.
- Header: `Usage — {workspaceName}`, subtitle `All-time totals; daily strip shows the last 14 days (UTC)`, Refresh button calling `loadWorkspaceUsage(id)` and disabled while `usageLoading`.
- Totals tiles (4): Input tokens, Output tokens, Cache hit %, Est. cost (`formatCost(totals.costUsd) ?? '—'`), using `formatTokens`/`cacheHitPercent`.
- Sessions table: label, provider, input, output, cached (`cacheReadTokens`), cost (`formatCost ?? '—'`), sorted as returned (descending tokens). Hide when no sessions.
- Models table: model, provider, input+output tokens, cost (`formatCost ?? '—'`).
- Daily strip: heading `Last 14 days (UTC)`; max = max over days of `totalPromptTokens(totals) + outputTokens`; render 14 vertical bars (`div` with height percentage, min 2px when >0, `title="{date}: {tokens} tokens"`), date labels every few bars (`MM-DD` from `date`). If all days have zero usage, show `No usage recorded yet.`
- Empty state when `workspaceUsage && workspaceUsage.totals.turnCount === 0`: explain usage is recorded for turns completed after token tracking was enabled.
- Error state: if `usageError`, show a rose-tinted banner with the message; if no workspace id, show `Open a workspace to see token usage.`
- Use existing Tailwind palette (`zinc-950/900/800`, `indigo`, `emerald`, `amber`, `rose`) and `rounded-lg border border-zinc-800` card styling consistent with other panes.

- [ ] **Step 2: Wire navigation**

- `useRuntimeStore.ts`: extend `CenterTab` with `'usage'`.
- `App.tsx`: import `UsagePane` and `BarChart3`; add the `Usage` button in the top nav row (same active styling pattern) and render `{activeTab === 'usage' && <UsagePane />}`.
- `Sidebar.tsx`: import `BarChart3`; add the `Usage` button next to `Connections` in the bottom group using the same active styling pattern.

- [ ] **Step 3: Verify typecheck and build**

Run: `cd apps/desktop && npm.cmd run typecheck && npm.cmd run build`
Expected: PASS with zero errors/warnings.

- [ ] **Step 4: Commit**

```bash
git add apps/desktop/src/components/UsagePane.tsx apps/desktop/src/App.tsx apps/desktop/src/components/Sidebar.tsx apps/desktop/src/store/useRuntimeStore.ts
git commit -m "feat: add workspace usage dashboard tab"
```

---

### Task 12: Full verification

**Files:** none (verification only).

- [ ] **Step 1: Build and test the .NET solution**

Run:
```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
dotnet build PocketPilot.sln -c Release
dotnet test PocketPilot.sln -c Release --no-build
```
Expected: build succeeds with 0 warnings; all tests pass.

- [ ] **Step 2: Typecheck and build the desktop app**

Run:
```bash
cd apps/desktop
npm.cmd run typecheck
npm.cmd run build
```
Expected: 0 errors, 0 warnings.

- [ ] **Step 3: Check the branch and commit any remaining fixes**

Run: `git status --short`
Expected: clean (or commit only fixes made during verification with a focused message and no AI attribution).

---

## Self-Review Notes

- Spec sections covered: contracts/events (Task 1), persistence + migration (Task 2), all-time workspace/session/model aggregation with all-outcome counting and 14-day UTC daily (Task 3), runtime capture on every outcome incl. failed/interrupted (Task 4), IPC (Task 5), Claude (Task 6), Codex per-turn deltas + legacy shape (Task 7), ACP best-effort (Task 8), desktop types/store/live no-double-count (Task 9), chat strip + turn footer (Task 10), workspace dashboard + navigation (Task 11), full verification (Task 12).
- Review Focus tests are placed: malformed provider usage (Tasks 6–8), Codex cumulative deltas (Task 7), null-cost mixed aggregation (Tasks 3, 9, 11), legacy DB migration (Task 2), failed-turn usage + terminal event usage (Task 4) and live snapshot replacement on terminal events (Task 9).
