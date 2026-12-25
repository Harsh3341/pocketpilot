# PocketPilot 2.0

**One workspace. Any agent. Any device. Your infrastructure.**

PocketPilot is a **local-first, cross-platform Agentic IDE** with optional **universal remote control** over Telegram, Discord, Slack, and CLI.

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![Electron + React](https://img.shields.io/badge/Desktop-Electron%20%2B%20React%2019-4f46e5)
![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20Linux%20%7C%20macOS-0078D4)
![License: MIT](https://img.shields.io/badge/license-MIT-22c55e)

![PocketPilot banner](assets/banner.svg)

No PocketPilot cloud account, no hosted relay server, no VPN, and no inbound port. Install PocketPilot, connect your existing **Claude Code**, **Codex**, or **ACP** installation, open a repository, and start working immediately. All messaging integrations are optional and use outbound connections only.

---

## Key Features

- **Agent-First Desktop IDE** (`apps/desktop`):
  - Multi-workspace & multi-session sidebar with live status indicators
  - Streaming agent chat, live tool activity timeline, and inline Approve/Deny & Question cards
  - **Provider-enforced Plan mode** for Claude Code and Codex, with a persistent Plan/Build switch and editable per-session checklist
  - **Review workspace** with changed-file summary, Monaco diffs, line comments, and direct feedback handoff to the agent
  - **Pull request feedback loop** that imports GitHub review summaries and inline comments, then sends selected items to the active agent
  - **Monaco Editor** (syntax highlighting, `Ctrl+S` save) and side-by-side **Monaco Diff Viewer**
  - Integrated **xterm.js** terminal and `Ctrl+K` command palette
  - **System-tray persistence** — closing the IDE window never stops running agents or remote channels
- **Multi-Agent Orchestration & Git Worktrees**:
  - **Cross-Agent Review**: Ask Claude Code to implement a feature and Codex to independently review its Git diff
  - **Parallel Agent Teams**: Launch multiple specialized agents in parallel, each isolated in its own Git worktree
  - **ACP Provider Support**: Register any stdio JSON-RPC ACP agent (e.g., OpenCode, Goose) via `POCKETPILOT_ACP_PROVIDERS`
- **Universal Remote Control (Optional, Outbound-Only)**:
  - **Telegram** (outbound long polling)
  - **Discord** (outbound Gateway v10 WebSocket + interactive approval buttons)
  - **Slack** (outbound Socket Mode WebSocket + Block Kit approval actions)
  - **Seamless Continuation & Single-Resolution Approvals**: Start in the IDE, approve from Discord/Slack/Telegram, and continue the same session
  - **Away Mode & "While You Were Away"**: Receive only high-signal remote notifications while away, and return to a concise summary banner in the IDE
- **OS Credential Store**:
  - Store messaging tokens encrypted in **Windows DPAPI (CurrentUser)**, **macOS Keychain**, or Linux `0600` private storage — configurable from the Desktop IDE `Connections` pane or `PocketPilot credentials` CLI.

---

## Quick Start

### Option A: Windows Setup Installer (Recommended)

Build (or download) the VS Code-style per-user Windows installer, which bundles both the Desktop IDE and the self-contained `.NET 10` runtime (no `.NET` installation required):

```powershell
.\scripts\package-desktop.ps1
```

Run `apps\desktop\release\PocketPilot-Setup-0.3.0.exe`. It installs per-user, creates Desktop/Start Menu shortcuts, adds **"Open with PocketPilot"** to Windows Explorer folder context menus, and adds the bundled `PocketPilot` CLI to your user `PATH`.

### Option B: Run from Source

**Prerequisites**: `.NET 10 SDK`, `Node.js 20+`, and your local `claude` and/or `codex` CLI logged in.

```powershell
# 1. Build & test the local .NET 10 runtime
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
dotnet build PocketPilot.sln -c Release
dotnet test PocketPilot.sln -c Release --no-build

# 2. Install Desktop IDE dependencies and launch
cd apps\desktop
npm.cmd install
npm.cmd start
```

Launching the Desktop IDE automatically connects to or starts the local `PocketPilot` background runtime over Named Pipe / Unix Domain Socket IPC.

---

## Optional Remote Channels Setup

All messaging platforms are optional. Configure tokens either in the Desktop IDE (**Connections -> OS Credential Store**), via CLI (`PocketPilot credentials set <KEY> <VALUE>`), or in `.env` (see `.env.example`):

| Channel | Required Settings | Transport |
| --- | --- | --- |
| **Telegram** | `TELEGRAM_BOT_TOKEN`, `TELEGRAM_ALLOWED_CHAT_ID`, `TELEGRAM_ALLOWED_USER_ID` | Outbound HTTPS long polling |
| **Discord** | `DISCORD_BOT_TOKEN`, `DISCORD_ALLOWED_CHANNEL_ID`, `DISCORD_ALLOWED_USER_ID` | Outbound Gateway v10 WebSocket |
| **Slack** | `SLACK_BOT_TOKEN` (`xoxb-`), `SLACK_APP_TOKEN` (`xapp-`), `SLACK_ALLOWED_CHANNEL_ID`, `SLACK_ALLOWED_USER_ID` | Outbound Socket Mode WebSocket |

For Telegram pairing, run `PocketPilot pair` and send any message to your bot.

---

## CLI Commands

```powershell
PocketPilot                                   # Start local runtime (+ any configured channels)
PocketPilot status                            # Show runtime, providers, channels, sessions, and pending decisions
PocketPilot approve <decision-id>             # Approve a pending tool decision
PocketPilot deny <decision-id>                # Deny a pending tool decision
PocketPilot away [on|off|clear]               # Toggle Away Mode or view/clear "While You Were Away" summary
PocketPilot credentials [list|set|delete]     # Manage encrypted OS credential store entries
PocketPilot pair                              # Discover Telegram chat & user IDs
```

---

## Documentation

- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) — System architecture, module breakdown, IPC protocol, and security model
- [AGENTS.md](AGENTS.md) — Context guide for Codex, Antigravity, and ACP coding agents
- [CLAUDE.md](CLAUDE.md) — Quick reference for Claude Code sessions
