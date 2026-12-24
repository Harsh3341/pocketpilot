# Token Usage Tracking — Design

Date: 2026-12-25
Status: Approved approach A (persisted per-turn usage + workspace dashboard)

## Intent and why

Agents invoked by PocketPilot report token consumption in their CLIs, but the runtime discards it. Users want to see, inside the Desktop IDE, the same kind of usage information the Claude Code / Codex terminal shows — context used against the model's window, tokens in/out, and reported cost — and a workspace-wide dashboard for reviewing where tokens and money go across sessions, models, and days.

## Goals

- Capture per-turn usage from each provider: input, output, cache-read, cache-write tokens, reported cost (USD), model name, context used, and context window.
- Show a terminal-like status strip for the active session in Chat: context gauge `12.4k/200k (6%)`, session tokens in/out, and reported cost.
- Show a compact per-turn usage line on completed turns.
- Add a workspace-wide **Usage** dashboard tab: totals, per-session breakdown, per-model breakdown, and a 14-day bar strip.
- Persist usage in SQLite with turns; migrate existing databases in place; expose usage over local IPC.

## Non-goals

- No billing-grade per-API-call ledger, invoices, or budget alerts/limits.
- No hardcoded pricing table; show cost only when the provider reports it.
- No usage display in Telegram/Discord/Slack or the CLI.
- No backfill for turns completed before this feature.

## Anti-goals

- Missing/unparseable usage must never fail or delay a turn.
- Never fabricate a cost or context window the provider did not report.

## Constraints

- `.NET 10` runtime is authoritative; Electron/React is a thin UI.
- Zero compiler warnings in C# and TypeScript.
- Existing `pocketpilot.db` files must upgrade without manual steps.
- Usage is metadata only; no secrets or credential values involved.

## Approaches considered

- **A — Persist per-turn usage in the runtime (chosen).** Providers report normalized usage; runtime stores it on the turn row, includes it on turn completion, and aggregates over IPC. Survives restarts, single source of truth for both the chat strip and the dashboard.
- **B — UI-only from streamed events.** No backend change, but stats vanish on restart and workspace-wide totals only cover loaded sessions. Rejected.
- **C — Per-call usage ledger table.** More accurate for multi-model daily trends, but more schema/testing work than needed for turn/session/workspace totals. Deferred; A can be evolved into C later.

## Design

### Contracts (`PocketPilot.Contracts`)

- `TurnUsageDto`:
  - `long InputTokens`, `OutputTokens`, `CacheReadTokens`, `CacheWriteTokens`
  - `decimal? CostUsd`
  - `string? Model`
  - `long? ContextUsedTokens`, `long? ContextWindowTokens`
  - `IReadOnlyList<ModelUsageDto>? Models` where `ModelUsageDto(string Model, long InputTokens, long OutputTokens, long CacheReadTokens, long CacheWriteTokens, decimal? CostUsd, long? ContextWindowTokens)`
- `TurnDto` gains `TurnUsageDto? Usage = null`.
- `TurnCompletedEvent` gains `TurnUsageDto? Usage = null`.
- New query DTOs:
  - `UsageTotalsDto(long InputTokens, long OutputTokens, long CacheReadTokens, long CacheWriteTokens, decimal? CostUsd, int TurnCount)`
  - `SessionUsageDto(string SessionId, string SessionLabel, string Provider, string WorkspaceId, UsageTotalsDto Totals, long? ContextUsedTokens, long? ContextWindowTokens, string? Model)`
  - `ModelUsageTotalsDto(string Model, string Provider, UsageTotalsDto Totals)`
  - `DailyUsageDto(string Date, UsageTotalsDto Totals)`
  - `WorkspaceUsageDto(string WorkspaceId, string WorkspaceName, int Days, UsageTotalsDto Totals, IReadOnlyList<SessionUsageDto> Sessions, IReadOnlyList<ModelUsageTotalsDto> Models, IReadOnlyList<DailyUsageDto> Daily)`
- New IPC methods: `usage.session` (`{ sessionId }` → `SessionUsageDto?`) and `usage.workspace` (`{ workspaceId, days? }` → `WorkspaceUsageDto`). Registered in `IpcJson`, `RuntimeIpcServer`, `RuntimeIpcClient`, `IRuntimeClient`, and the desktop bridge types. Workspace lookup by id (not path) and `days` clamped to 1..90 (default 14).

### Provider capture (`PocketPilot.Core`, providers)

- Add `TurnUsageEvent(string SessionId, string TurnId, TurnUsageDto Usage, DateTimeOffset Timestamp)` to the `RuntimeEvent` hierarchy (`"turn_usage"`). Providers publish the latest cumulative snapshot whenever the CLI reports usage; the runtime keeps the latest per live turn.
- `ClaudeProvider`: on the CLI `result` event, read `usage` (`input_tokens`, `output_tokens`, `cache_read_input_tokens`, `cache_creation_input_tokens`), `total_cost_usd`, and `modelUsage` (per-model tokens/cost/`contextWindow`); sum `modelUsage` for totals when present, otherwise fall back to `usage`. Context used = prompt-side tokens of the last assistant message (`input_tokens + cache_read_input_tokens + cache_creation_input_tokens`) when observed, else the result usage; context window = `contextWindow` from `modelUsage`. Emit a `TurnUsageEvent` before turn end. Assistant messages that carry `message.usage` may also update context-used live.
- `CodexProvider`: handle token-usage notifications from the app-server (`thread/tokenUsage/updated`, `tokenUsage.total`/`last` with input/cached input/output/reasoning output tokens and `modelContextWindow`; also accept legacy `token_count` with `info.total_token_usage` and `model_context_window`). Map cached input to cache-read; map `reasoningOutputTokens` into output if not already included; emit `TurnUsageEvent`. Cost stays `null`.
- `AcpProvider`: best-effort; if `session/update` carries `usage_update`/usage fields, map used context and window; otherwise emit nothing. Cost stays `null`.
- Parsing never throws out of the turn; unknown or malformed fields are ignored.

### Runtime and persistence (`PocketPilot.Runtime`)

- `TurnEventCollector` captures `TurnUsageEvent` into `LiveTurn.Usage` (latest wins) and still publishes it to the event bus.
- On turn completion, `SqliteSessionStore.CompleteTurn` persists usage with the turn, and `TurnCompletedEvent` carries the final `Usage`.
- `turns` table gains nullable columns via `EnsureColumnExists`: `input_tokens`, `output_tokens`, `cache_read_tokens`, `cache_write_tokens`, `cost_usd REAL`, `model TEXT`, `context_used_tokens`, `context_window_tokens`, `models_json TEXT`. Existing rows read as zero/null usage.
- `ListTurns` and `ReadTurn` return usage; new store methods `GetSessionUsage(sessionId)` and `GetWorkspaceUsage(workspaceId, days)`. Workspace aggregation joins `turns`→`sessions`, sums flat columns for totals/per-session/per-day (grouped by UTC date of `started_at`), and computes per-model totals from `models_json` when present, else the turn's `model`. Session `contextUsedTokens`/`contextWindowTokens`/`model` come from the latest turn that has usage.
- Add an index on `turns(session_id, started_at)` already exists; no extra index needed at local scale.

### Desktop UI (`apps/desktop`)

- Types + store: mirror new DTOs/event; handle `turn_usage` / `turn_completed` usage on turns; load `usage.session` for the active session and refresh on `turn_completed`; load `usage.workspace` when the Usage tab or active workspace opens and on `turn_completed`.
- **Chat status strip** (above the composer, terminal-style): context gauge `12.4k/200k (6%)` with a thin progress bar (hidden if context is unknown), session totals `12.4k in · 3.2k out`, cache share when cache tokens exist, and `$0.42 est.` when cost is reported. Compact and single-line; wraps on narrow widths.
- **Per-turn footer**: on completed turns with usage, a muted line `12.4k in · 3.2k out · 1.2k cached · $0.12`.
- **Usage tab**: new `UsagePane` reachable from the top nav (alongside Chat/Editor/Diff and the other panes) and sidebar; scoped to the active workspace. Shows totals tiles (input, output, cache hit %, est. cost), a per-session list, a per-model list, and a 14-day bar strip rendered with plain divs (no chart library). Empty state explains that usage is recorded for turns completed after the feature was enabled. Refresh button; shows error state if the runtime call fails.
- Formatting helpers: compact token formatting (`1.24M`, `12.4k`) and a shared percentage helper.

### Verification

- .NET unit tests: Claude result parsing (with/without `modelUsage`, cache fields, missing usage), Codex token-usage parsing, store migration on a legacy schema, persistence/round-trip of usage, workspace aggregation (sessions/models/days, null cost handling), session latest context.
- Existing tests updated for new constructor parameters/defaults.
- `dotnet build PocketPilot.sln -c Release`, `dotnet test --no-build`, `npm.cmd run typecheck`, `npm.cmd run build` all clean.

## Calls made (not explicitly chosen by user)

- Chat shows both a session strip above the composer and a per-turn footer; the strip mirrors the terminal status line.
- Usage tab is scoped to the active workspace, with a fixed 14-day strip (backend allows 1–90 days).
- Cost is provider-reported only; Codex/ACP may show tokens without cost.
- Historical turns display no usage rather than being estimated.

## What is left to the builder

- Exact Codex app-server notification shape must be confirmed against the installed CLI during implementation; support both `thread/tokenUsage/updated` and legacy `token_count`.
- Exact ACP usage update fields are optional/best-effort.
- UI styling details consistent with existing Tailwind tokens and dark/light theme.
