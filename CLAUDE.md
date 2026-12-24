# CLAUDE.md — PocketPilot 2.0 Guide for Claude Code

See [AGENTS.md](AGENTS.md) and [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for the complete architecture, IPC methods, and project layout.

## Quick Reference

- **Stack**: `.NET 10` (C#) local runtime + SQLite + NDJSON JSON-RPC 2.0 (Named Pipes / Unix Sockets) + Electron / React 19 / TypeScript / Vite / Tailwind CSS v4 / Monaco Editor / xterm.js / Zustand.
- **Providers**: `PocketPilot.Providers.Claude`, `PocketPilot.Providers.Codex`, `PocketPilot.Providers.Acp` (generic stdio JSON-RPC ACP).
- **Channels (optional, outbound-only)**: `PocketPilot.Channels.Telegram`, `PocketPilot.Channels.Discord`, `PocketPilot.Channels.Slack`.
- **Credential Storage**: `src/PocketPilot.Core/OsCredentialStore.cs` (Windows DPAPI CurrentUser, macOS Keychain, Linux `0600`).

## Build & Verify

```powershell
# .NET 10 solution & tests
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
dotnet build PocketPilot.sln -c Release
dotnet test PocketPilot.sln -c Release --no-build

# Desktop IDE (use npm.cmd on Windows PowerShell)
cd apps\desktop
npm.cmd run typecheck
npm.cmd run build

# Full Windows Setup Installer (bundles self-contained .NET 10 runtime)
.\scripts\package-desktop.ps1
```

## Non-Negotiable Rules

1. **Feature branches**: Always branch using `F-<word>-<word>`.
2. **Feature-by-feature commits**: Keep commits focused, atomic, and compiling.
3. **No AI traces in commits**: Never add `Co-Authored-By` or AI mentions in commit messages.
4. **Keep the backend in `.NET 10`**: Electron (`apps/desktop/electron/`) is a thin UI + PTY + IPC bridge; authoritative state lives in `PocketPilot.Runtime`.
5. **Never leak secrets**: `credentials.status` only exposes key names, never values; keep `IsSecret` question inputs local-only.
6. **Zero compiler warnings**: Fix all C# and TypeScript warnings before committing.
