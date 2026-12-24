---
trigger: always_on
---

# PocketPilot 2.0 Workspace Rules

Read `AGENTS.md` and `docs/ARCHITECTURE.md` before making architectural changes.

## Project Summary
- **Backend**: `.NET 10` (C#) local runtime (`src/PocketPilot.*`), SQLite persistence, NDJSON JSON-RPC 2.0 IPC over Named Pipes / Unix Domain Sockets, OS credential store (`OsCredentialStore`), native Claude/Codex + generic ACP providers, and optional outbound-only Telegram, Discord, and Slack adapters.
- **Desktop IDE**: Electron + React 19 + TypeScript + Vite + Tailwind CSS v4 + Monaco Editor + xterm.js + Zustand (`apps/desktop/`).
- **Installer**: VS Code-style per-user NSIS installer built via `scripts/package-desktop.ps1` bundling self-contained `PocketPilot.exe`.

## Mandatory Conventions
- Always work on a dedicated feature branch named `F-<word>-<word>`.
- Commit feature-by-feature in clean, compiling commits.
- **Never include AI traces** (`Co-Authored-By`, model names, AI mentions) in commit messages.
- On Windows PowerShell, invoke `npm.cmd` / `npx.cmd` instead of `npm` / `npx`, and set `$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'` for `dotnet` commands.
- Do not rewrite the `.NET 10` runtime in TypeScript or Rust; keep Electron as a thin UI/PTY/IPC shell.
- Keep C# compiler warnings and TypeScript errors at 0, and verify `dotnet test PocketPilot.sln -c Release` passes before committing.
