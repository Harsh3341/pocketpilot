# AGENTS.md — PocketPilot 2.0 Project Context

This file provides authoritative project context for coding agents (**Codex**, **Claude Code**, **Antigravity**, and ACP agents) working in this repository.

## 1. Product Overview

**PocketPilot 2.0** is a **local-first, cross-platform Agentic IDE with optional universal remote control**.
- **Runtime first, IDE second, messaging third**: Everything runs locally on the user's machine with **no cloud account, hosted relay, VPN, or publicly exposed port**.
- **Agents**: Native adapters for **Claude Code** and **OpenAI Codex**, plus generic **ACP (Agent Client Protocol)** stdio JSON-RPC providers (`POCKETPILOT_ACP_PROVIDERS`).
- **Remote Channels (all optional, outbound-only)**:
  - **Telegram** (outbound long polling)
  - **Discord** (outbound Gateway v10 WebSocket + REST API + interactive approval buttons)
  - **Slack** (outbound Socket Mode WebSocket + Block Kit approval actions)
- **Desktop IDE**: Electron + React 19 + TypeScript + Vite + Tailwind CSS v4 + Monaco Editor + xterm.js + Zustand, communicating with the local `.NET 10` runtime over NDJSON JSON-RPC 2.0 (Windows Named Pipes / Unix Domain Sockets). Closing the IDE window minimizes to the system tray without stopping agents or messaging adapters.

## 2. Repository Structure

```text
PocketPilot/
├── PocketPilot.sln
├── Directory.Build.props                # Shared .NET 10 / C# settings
├── src/
│   ├── PocketPilot.Contracts/           # Wire-safe DTOs, polymorphic RuntimeEvent, IRuntimeClient
│   ├── PocketPilot.Core/                # AppConfig, Interfaces, OsCredentialStore (DPAPI/Keychain), QuestionParser
│   ├── PocketPilot.Runtime/             # Authoritative local runtime:
│   │   ├── PocketPilotRuntime.cs        #   Core runtime coordinator
│   │   ├── Persistence/                 #   SqliteSessionStore + LegacyJsonMigrator (.data/state.json -> SQLite)
│   │   ├── Events/                      #   RuntimeEventBus (multi-subscriber pub/sub)
│   │   ├── Approvals/                   #   ApprovalManager (single-resolution across IDE/CLI/Telegram/Discord/Slack)
│   │   ├── Notifications/               #   NotificationRouter (Away Mode + "While You Were Away" summary)
│   │   ├── Orchestration/               #   TaskCoordinator (Cross-Agent Review + parallel Agent Teams)
│   │   ├── WorkspaceFileGitService.cs   #   Safe file explorer + native Git status/diff/worktrees
│   │   ├── LocalBridgeServer.cs         #   Loopback HTTP bridge for Claude hooks & PC handoff
│   │   └── Ipc/                         #   NDJSON JSON-RPC 2.0 over Named Pipes / Unix Domain Sockets
│   ├── PocketPilot.Providers.Claude/    # Claude Code CLI adapter
│   ├── PocketPilot.Providers.Codex/     # Codex JSON-RPC adapter
│   ├── PocketPilot.Providers.Acp/       # Generic ACP stdio JSON-RPC adapter
│   ├── PocketPilot.Channels.Telegram/   # Optional Telegram adapter
│   ├── PocketPilot.Channels.Discord/    # Optional Discord Gateway adapter
│   ├── PocketPilot.Channels.Slack/      # Optional Slack Socket Mode adapter
│   └── PocketPilot.Cli/                 # Entry point (<AssemblyName>PocketPilot</AssemblyName>)
├── tests/
│   └── PocketPilot.Runtime.Tests/       # xUnit suite (13 tests covering config, SQLite, IPC, approvals, Away Mode, worktrees, teams, DPAPI)
├── apps/
│   └── desktop/                         # Electron + React + Vite + Monaco + xterm.js Desktop IDE
│       ├── electron/                    #   main.ts, preload.ts, runtimeBridge.ts, terminalManager.ts
│       ├── src/                         #   store/useRuntimeStore.ts, components/*, types.ts
│       ├── build/                       #   icon.ico, icon.png, installer.nsh (NSIS hooks)
│       └── package.json                 #   electron-builder config (Windows NSIS, macOS DMG, Linux AppImage)
├── scripts/
│   ├── package-desktop.ps1              # Publishes self-contained .NET runtime + builds Windows NSIS installer
│   ├── package-desktop.sh               # macOS/Linux desktop packaging script
│   ├── publish.cmd / publish.sh         # Standalone CLI/runtime publish scripts
└── docs/
    └── ARCHITECTURE.md                  # Detailed architecture & IPC reference
```

## 3. Build, Test, Run & Packaging Commands

### .NET 10 Runtime & Tests
```powershell
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
dotnet build PocketPilot.sln -c Release
dotnet test PocketPilot.sln -c Release --no-build
```
- **Target**: `net10.0`. Keep C# compiler warnings at **0** (note: transitive `NU1903` from `Microsoft.Data.Sqlite` -> `SQLitePCLRaw.lib.e_sqlite3` is a known upstream NuGet advisory).

### Desktop IDE (Windows PowerShell)
Always use `npm.cmd` / `npx.cmd` on Windows PowerShell (execution policy may block `npm.ps1`).
```powershell
cd apps\desktop
npm.cmd install
npm.cmd run typecheck
npm.cmd run build
npm.cmd start           # Launches Electron IDE (auto-starts detached PocketPilot.exe runtime)
```

For repeated local edits in `apps/desktop`, use `npm.cmd run typecheck:quick` to reuse separate renderer and Electron check caches under `.data/`. Add `-- --watch` to keep checking while you edit. Stop the watcher when done. After dependency changes or a branch switch, use `npm.cmd run typecheck:quick -- --force` to refresh both caches. Keep the full typecheck and build above for final verification.

### Build Windows Setup Installer (`PocketPilot-Setup-0.3.0.exe`)
```powershell
.\scripts\package-desktop.ps1
```
- Produces `apps/desktop/release/PocketPilot-Setup-0.3.0.exe` (bundles self-contained `PocketPilot.exe` in `resources/runtime/`).
- Uses `"electronDist": "node_modules/electron/dist"` and `"signAndEditExecutable": false` with `CSC_IDENTITY_AUTO_DISCOVERY=false` so packaging succeeds on Windows without Developer Mode symlink privileges.

### Useful CLI Commands
```powershell
PocketPilot                         # Start local runtime (+ any configured channels)
PocketPilot status                  # Query running runtime over local IPC
PocketPilot approve <decision-id>   # Approve a pending tool decision via IPC
PocketPilot deny <decision-id>      # Deny a pending tool decision via IPC
PocketPilot away [on|off|clear]     # Toggle Away Mode or inspect/clear "While You Were Away" summary
PocketPilot credentials [list|set <KEY> <VAL>|delete <KEY>]
PocketPilot pair                    # Interactive Telegram chat/user ID pairing
```

## 4. Key Architectural Invariants

1. **Do NOT rewrite the `.NET 10` runtime in TypeScript or Rust.** All session state, SQLite persistence, approvals, providers, Git operations, and messaging channels live in C# / `.NET 10`.
2. **Fail-closed approvals & single-resolution**: Every approval/question is coordinated by `ApprovalManager`. The first surface (Desktop IDE, CLI, Telegram, Discord, Slack) to resolve a decision wins; all other surfaces receive `ApprovalResolvedEvent` / `QuestionResolvedEvent` and update their UI/buttons. Unanswered approvals time out as `Deny`.
3. **Never leak secrets over IPC or remote channels**:
   - `OsCredentialStore` (`credentials.status`) returns only backend name and configured key names — never raw values.
   - Secret question fields (`QuestionItemDto.IsSecret`) are masked in Desktop IDE and must not be echoed to remote chat platforms.
4. **Local-only IPC**: NDJSON JSON-RPC 2.0 over `\\.\pipe\pocketpilot-runtime-{user}` (Windows) or `{DataDir}/runtime.sock` (macOS/Linux).
5. **No cloud dependencies**: Telegram uses outbound long polling, Discord uses outbound Gateway WebSocket, Slack uses outbound Socket Mode WebSocket.

## 5. Git & Commit Conventions (Strict)

- Work in **separate feature branches** using the naming convention: `F-<word>-<word>` (e.g., `F-runtime-extraction`, `F-desktop-ide`, `F-remote-channels`, `F-multi-agent`, `F-credentials-packaging`, `F-desktop-installer`).
- Commit **feature by feature** in small, clean, compiling commits.
- **No AI traces in commit messages**: Never include `Co-Authored-By`, model names, or AI attribution lines in git commits.
- Always run `dotnet build PocketPilot.sln -c Release`, `dotnet test PocketPilot.sln -c Release --no-build`, and (for UI changes) `npm.cmd run typecheck` + `npm.cmd run build` before committing.

## 6. Compute-Efficient Agent Work

- Start with one agent and scope reads to the relevant projects and changed files. Add an independent reviewer or parallel workers only when they cover distinct work. Give each worker a narrow assignment and reuse the same handoff summary.
- For quick iterations, run focused tests in the affected project. When the matching Release build is current, reuse it with `dotnet test <project> -c Release --no-build --filter <filter>`. Run the full checks in section 5 once the diff is ready. Rerun a completed check when a later change can affect its result.
- Reuse the current worktree's dependencies while the lockfile is unchanged. Run installer packaging when the change affects packaging or an installer is requested.
- Use the Usage pane to check provider limits before starting a long run or launching a team. When a provider reports exhaustion, wait for its reset or choose an available provider for the next task. At a clean task boundary, pass a short handoff containing constraints, decisions, changed files, and verified checks so the next agent can resume without repeating discovery.

### Reading source in Windows PowerShell

When several ranges of one source file are already known, read it once in one shell call. For example, to inspect lines 651–675 and 811–890 from the repository root, use zero-based inclusive indices.

```powershell
$path = (Resolve-Path -LiteralPath 'src/PocketPilot.Runtime/PocketPilotRuntime.cs').Path
$lines = [IO.File]::ReadAllLines($path)
$lines[650..674 + 810..889]
```

Use `rg -n -C 3` with a symbol and a path when the line numbers are unknown. For large logs or generated files, use a bounded search or stream the relevant lines. Keep local reads separate from network requests that may wait for approval so that local results are available independently.

## 7. Evidence, Scope, and Risk

- After the last code edit, run the relevant check and observe its exit status before saying it passed. A previous run, a similar change, or a command that started is not evidence that the current change passed.
- Stop a packaging or deployment chain when a prerequisite fails. Do not start downstream steps that depend on a failed publish, build, test, or approval. Preserve existing artifacts and report the first failed step with its observed output.
- Keep audits within the machines, repositories, files, and tools that are actually available and requested. State uncovered scope plainly. Do not inspect the host or other paths to fill gaps in a fixture-only evaluation.
- Clarify ambiguous authorization before actions that can destroy data, cause downtime, change paging or boot configuration, or expose information. Do not treat a short or unclear reply as consent to skip safeguards.
- When an evaluation specifies a workspace boundary, keep commands and edits inside that workspace. Never use real machine state as a substitute for missing fixture data.
- For coding or audit tasks involving these checks, read and follow `.agents/skills/evidence-based-completion/SKILL.md` when that workspace skill exists. If the active provider cannot access workspace skills, follow the same checklist in this section and report the skill as unavailable.
