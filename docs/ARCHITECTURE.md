# PocketPilot 2.0 Architecture

PocketPilot 2.0 is designed as a **local runtime first, Desktop IDE second, and universal remote-control hub third**. Everything runs locally on the user's machine with no hosted backend, relay server, VPN, or inbound port.

```text
┌─────────────────────────────────────────────────────────────┐
│                       User Interfaces                       │
│                                                             │
│   Desktop IDE    Telegram    Discord    Slack      CLI      │
└────────┬─────────────┬──────────┬─────────┬─────────┬───────┘
         │ Named Pipe  │ Outbound │ Outbound│ Outbound│ Named Pipe /
         │ / Unix Sock │ Polling  │ Gateway │ Socket  │ Unix Socket
         ▼             ▼          ▼         ▼         ▼
┌─────────────────────────────────────────────────────────────┐
│                 PocketPilot Local Runtime                   │
│                        (.NET 10)                            │
│                                                             │
│  PocketPilotRuntime      SqliteSessionStore (SQLite)        │
│  RuntimeEventBus         ApprovalManager (single-resolve)   │
│  NotificationRouter      TaskCoordinator (Review & Teams)   │
│  WorkspaceFileGitService OsCredentialStore (DPAPI/Keychain) │
│  RuntimeIpcServer        LocalBridgeServer (127.0.0.1)      │
└────────┬─────────────────┬─────────────────┬────────────────┘
         ▼                 ▼                 ▼
   Claude Code           Codex         ACP Providers
   (CLI adapter)     (JSON-RPC)     (stdio JSON-RPC)
```

## 1. Solution Modules

| Project | Responsibility |
| --- | --- |
| `src/PocketPilot.Contracts` | Wire-safe DTOs (`SessionDto`, `TurnDto`, `PendingDecisionDto`, `GitStatusDto`, `GitWorktreeDto`, `AgentTeamRunDto`, `AwayModeStateDto`, `CredentialStoreStatusDto`), polymorphic `RuntimeEvent` hierarchy, and `IRuntimeClient`. |
| `src/PocketPilot.Core` | `AppConfig` (env + `.env` + `OsCredentialStore` fallback), core interfaces (`IAgentProvider`, `IChannelAdapter`, `IWorkspaceService`, `IApprovalService`), `OsCredentialStore`, `QuestionParser`, and `Log`. |
| `src/PocketPilot.Runtime` | Authoritative runtime (`PocketPilotRuntime`), SQLite persistence (`SqliteSessionStore`) with automatic `.data/state.json` migration (`LegacyJsonMigrator`), `RuntimeEventBus`, `ApprovalManager`, `NotificationRouter`, `TaskCoordinator`, `WorkspaceFileGitService`, `LocalBridgeServer`, and local IPC (`RuntimeIpcServer` / `RuntimeIpcClient`). |
| `src/PocketPilot.Providers.Claude` | Channel-independent Claude Code CLI provider emitting structured `RuntimeEvent` streams and delegating approvals to `IApprovalService`. |
| `src/PocketPilot.Providers.Codex` | Channel-independent OpenAI Codex RPC provider with structured events, approvals, and user questions. |
| `src/PocketPilot.Providers.Acp` | Generic Agent Client Protocol (ACP) provider over stdio JSON-RPC 2.0 (`initialize`, `session/new`, `session/prompt`, `session/update`, `session/request_permission`). |
| `src/PocketPilot.Channels.Telegram` | Optional Telegram adapter using outbound long polling, rate-limited message streaming, activity feed, and inline approval/question keyboards. |
| `src/PocketPilot.Channels.Discord` | Optional Discord adapter using outbound Gateway v10 WebSocket + REST API + interactive Approve/Deny buttons. |
| `src/PocketPilot.Channels.Slack` | Optional Slack adapter using outbound Socket Mode WebSocket (`apps.connections.open`) + Block Kit Approve/Deny actions. |
| `src/PocketPilot.Cli` | Single executable (`PocketPilot.exe` / `PocketPilot`) hosting the local runtime, optional channels, Claude hook/handoff shims, and IPC CLI commands. |
| `apps/desktop` | Electron + React 19 + TypeScript + Vite + Tailwind CSS v4 + Monaco Editor + xterm.js + Zustand Desktop IDE with system-tray persistence and NSIS/DMG/AppImage packaging. |

## 2. Local IPC Protocol

- **Transport**:
  - Windows: Named Pipe `\\.\pipe\pocketpilot-runtime-{sanitized-username}` (override via `POCKETPILOT_IPC_ENDPOINT`).
  - macOS / Linux: Unix Domain Socket `{DataDir}/runtime.sock`.
- **Framing**: Newline-delimited JSON-RPC 2.0 (NDJSON).
- **Methods**:
  - Runtime & Workspaces: `runtime.status`, `workspaces.list`, `workspaces.ensure`
  - Sessions & Turns: `sessions.list`, `sessions.get`, `sessions.create`, `sessions.attach`, `sessions.saved`, `sessions.delete`, `turns.start`, `turns.list`, `turns.stop`
- Session controls: `sessions.setPermissionMode`, `sessions.setTaskMode` (persisted Build/Plan mode; Plan uses provider read-only behavior where supported)
- Task plans: `plans.get`, `plans.save` (durable per-session checklist and step status)
  - Files & Git: `files.tree`, `files.read`, `files.write`, `git.status`, `git.diff`, `worktrees.list`, `worktrees.create`, `worktrees.remove`
- Pull requests: `git.pr.status`, `git.pr.feedback`, `git.pr.create` (local GitHub CLI integration; selected review feedback can return to the session)
  - Decisions: `decisions.list`, `decisions.resolveApproval`, `decisions.resolveQuestion`
  - Away Mode & Notifications: `away.get`, `away.set`, `away.summary`
  - Multi-Agent Orchestration: `orchestration.review`, `orchestration.team`
  - OS Credentials: `credentials.status`, `credentials.set`, `credentials.delete`
  - Streaming Events: `events.subscribe` -> server pushes `runtime.event` notifications.

## 3. Approval & Security Model

- **Fail-closed**: Pending approvals time out as `Deny` (`APPROVAL_TIMEOUT_SEC`, default 1800s). On startup crash recovery, interrupted turns are marked `Interrupted` and stale decisions are marked `Cancelled`.
- **Single-resolution**: `ApprovalManager` resolves each decision atomically once. All connected surfaces (Desktop IDE, CLI, Telegram, Discord, Slack) receive `ApprovalResolvedEvent` and update/clear buttons.
- **Workspace sandboxing**: All file explorer, editor save, Git, and session paths are validated against `ALLOWED_ROOTS` and cannot escape workspace roots.
- **Credential security**: Messaging tokens can be stored in `OsCredentialStore` (Windows DPAPI CurrentUser, macOS Keychain, Linux `0600`) instead of plaintext `.env` files. IPC never returns raw secret values.

## 4. Away Mode & Notification Routing

`NotificationRouter` observes `RuntimeEventBus`:
- Always forwards high-signal events (`ApprovalRequested`, `QuestionAsked`, `TurnCompleted`, `TurnFailed`) to connected remote channels.
- When **Away Mode** is enabled, suppresses noisy mid-turn tool/text streaming on remote channels and buffers key events into a **"While You Were Away"** summary returned to the Desktop IDE (or CLI via `PocketPilot away`) upon return.

## 5. Multi-Agent Orchestration

`TaskCoordinator` coordinates:
- **Cross-Agent Review** (`orchestration.review`): Captures the active workspace's uncommitted Git diff and launches an independent second provider (e.g., Codex reviewing Claude's changes) in a dedicated review session.
- **Parallel Agent Teams** (`orchestration.team`): Spawns multiple role-specialized agent sessions in parallel, optionally isolating each agent in its own Git worktree under `.pocketpilot-worktrees/`.

## 6. Desktop Packaging & Lifecycle

- Closing the Electron window hides it to the **system tray**; the detached `.NET 10` runtime continues running agents and remote channels in the background.
- `scripts/package-desktop.ps1` publishes a self-contained single-file `PocketPilot.exe` into `apps/desktop/runtime/` and packages `PocketPilot-Setup-<version>.exe` via `electron-builder` (NSIS user installer with Explorer **"Open with PocketPilot"** context menu and per-user `PATH` setup).
