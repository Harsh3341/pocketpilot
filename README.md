# PocketPilot

**Control Claude Code and Codex from Telegram** — send prompts, watch live terminal activity, approve tool calls from your phone, and resume saved sessions.

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20Linux%20%7C%20macOS-0078D4)
![License: MIT](https://img.shields.io/badge/license-MIT-22c55e)

![PocketPilot banner](assets/banner.svg)

PocketPilot is a self-hosted Telegram bot for **Claude Code** and **OpenAI Codex**. It runs on your laptop, keeps commands and permissions local, and sends approval requests to Telegram so you can keep working when you step away from the keyboard.

No public server, no inbound port, no VPN, and no Anthropic or OpenAI remote-control relay. The laptop only makes outbound HTTPS requests to Telegram, so it works from any network on your phone.

## Features

- **Prompt from your phone** — send text to an active Claude Code or Codex session and read the reply in Telegram.
- **Send photos and screenshots** — attach an image (or image document) with an optional caption; it is downloaded to the data directory, passed to the agent as an image, and removed after the turn.
- **Approve tools remotely** — gated commands, file edits, and permission requests arrive with **Approve** / **Deny** buttons.
- **Live terminal activity** — a compact trace shows commands, file edits, thinking, approval waits, exit codes, and command output.
- **Telegram menu buttons** — start sessions, switch sessions, attach saved conversations, check status, and stop turns without typing commands.
- **Resume saved sessions** — list previous Claude Code and Codex conversations and continue them from Telegram.
- **Rate-limited by design** — one message/edit per chat every 1.1 seconds, with activity edits every 2.5 seconds and bounded message lengths.
- **Fail closed** — unanswered approvals are denied; a stopped bot or unreachable bridge never auto-approves.
- **Self-hosted** — sessions, transcripts, and approval traffic stay on your machine (aside from Telegram's own chat storage).

## Requirements

- Windows, Linux, or macOS — **no .NET install needed** when using a prebuilt release binary
- Or, to build from source: the .NET 10 SDK
- `claude` and `codex` installed and already logged in on the laptop
- A free Telegram bot from [@BotFather](https://t.me/BotFather)

## Quick start

1. Create a bot in BotFather and copy its token.

2. Configure:

   ```bash
   cp .env.example .env
   ```

   On Windows PowerShell use `Copy-Item .env.example .env` instead.

   Put the token in `TELEGRAM_BOT_TOKEN` and set `ALLOWED_ROOTS` to the folder holding your projects, for example `~/Projects` (or `E:\Projects` on Windows).

3. Find your Telegram IDs. Start the pairing helper, then send any message to your bot from your phone:

   ```bash
   dotnet run -- pair
   ```

   It prints:

   ```text
   TELEGRAM_ALLOWED_CHAT_ID=123456789
   TELEGRAM_ALLOWED_USER_ID=123456789
   ```

   Copy both into `.env`.

4. Start PocketPilot

   Download the release archive for your platform from the GitHub Releases page, unpack it next to your `.env`, and run the `PocketPilot` binary (`PocketPilot.exe` on Windows). It is self-contained and includes the .NET runtime.

   Or build a self-contained binary yourself (requires the .NET 10 SDK only on the build machine):

   ```bash
   scripts/publish.sh      # Linux and macOS
   scripts\publish.cmd     # Windows
   ```

   Then run `./publish/PocketPilot` (or `.\publish\PocketPilot.exe`). For development you can still use `dotnet run`.

   Or run it in Docker — see [Docker](#docker).

5. In Telegram:

   ```text
   /new claude ~/Projects/my-app
   ```

   Send a normal message next. When Claude wants to run a gated tool, approve or deny it from the phone. Use `/new codex ~/Projects/my-app` for Codex (or a Windows path such as `E:\Projects\my-app`).

Send `/start` or `/menu` once to show the persistent button menu.

## Commands

| Command | What it does |
| --- | --- |
| `/new claude <path>` | Create and activate a Claude Code session in `<path>` |
| `/new codex <path>` | Create and activate a Codex session in `<path>` |
| `/attach` | List recent saved Claude and Codex sessions under `ALLOWED_ROOTS` |
| `/attach <id>` | Attach to a saved session (engine detected automatically) |
| `/attach claude <id>` | Attach explicitly to a saved Claude session |
| `/attach codex <id>` | Attach explicitly to a saved Codex session |
| `/sessions` | List sessions for this chat |
| `/use <id>` | Switch the active session |
| `/status` | Show the active session and whether it is working |
| `/stop` | Stop the current turn |
| `/menu` | Show the persistent button menu |
| `/help` | Show help |

Anything that is not a command is sent to the active session as the next user message.

## Telegram buttons

The persistent menu at the bottom of the chat provides:

- **New** — choose Claude or Codex, then pick a project folder
- **Sessions** — switch to an existing session
- **Attach** — resume a saved conversation
- **Status** — show the active session
- **Stop** — stop the current turn
- **Help** — show help

## Live activity

While a turn runs, an **Activity** message shows a terminal-style trace: commands, file edits, thinking, approval waits, exit codes, and a short tail of command output. It updates in place instead of sending a message for every event.

- At most one message/edit per chat every 1.1 seconds
- Activity edits at most every 2.5 seconds
- Activity keeps the latest 3,600 characters
- Assistant replies stream separately and split at 3,800 characters

## Resume saved sessions

`/attach` scans Claude Code transcripts under `~/.claude/projects` and Codex threads through `codex app-server`, then lists conversations whose project directories are inside `ALLOWED_ROOTS`.

Tap a conversation or send `/attach <id>` to continue it. PocketPilot resumes with `claude --resume` or Codex `thread/resume`, preserving the prior history.

Stop the old terminal process before attaching so two processes do not write to the same conversation.

## Move a session between Telegram and the PC

Both directions resume the same Claude Code conversation or Codex thread, so the full history carries over.

- **Telegram → PC (Claude)**: send `/pc` (or `/desktop`) while a Claude session is active. PocketPilot stops any running turn, opens a terminal window on the PC in the project folder running `claude --resume <id>`, and removes the session from Telegram. Bring it back later with `/attach <id>`.
- **Telegram → PC (Codex)**: send `/pc` while a Codex session is active. PocketPilot opens a terminal running `codex resume <thread-id>` and removes the session from Telegram; bring it back with `/attach <thread-id>`.
- **PC → Telegram (Claude)**: in a Claude Code terminal, run `/to-telegram`. Claude closes and the bot attaches the session, makes it active, and continues it with the message "hi continuing from here". The slash command is installed to `~/.claude/commands/to-telegram.md` when the bot starts; set `HANDOFF_SEED_MESSAGE` to change the seed text.
- **PC → Telegram (Codex)**: in a Codex session, tell it to use the `to-telegram` skill (for example `$to-telegram` or "move this session to Telegram"). Codex runs `PocketPilot handoff --codex`, closes, and the bot attaches and continues the thread. The skill is installed to `~/.codex/skills/to-telegram/SKILL.md` when the bot starts. You can also run `PocketPilot handoff --codex --session <thread-id>` yourself from the project folder.

The bot and the terminal must be on the same machine.

## Docker

The image bundles the .NET runtime, `git`, and the `claude` and `codex` CLIs, so the host needs only Docker.

1. Put your Telegram token and chat/user IDs in `.env` (see [Quick start](#quick-start)). The compose file overrides `ALLOWED_ROOTS` to `/projects`, so point `POCKETPILOT_PROJECTS` at the folder you want mounted there.

2. Start it:

   ```bash
   docker compose up -d --build
   ```

   The container mounts `./data` for bot state, `${POCKETPILOT_PROJECTS:-~/Projects}` at `/projects`, and your host `~/.claude`, `~/.claude.json`, and `~/.codex` so `claude` and `codex` reuse your existing logins.

3. Pair from inside the container if you do not have IDs yet:

   ```bash
   docker compose run --rm pocketpilot dotnet PocketPilot.dll pair
   ```

4. In Telegram, use container paths under `/projects`, for example:

   ```text
   /new claude /projects/my-app
   ```

Note: `/pc` opens a terminal window on the host, so moving a session to a PC terminal is not available inside a container. `/to-telegram` and the Codex `to-telegram` skill work for sessions running inside the container.

## How it works

```text
Telegram app
     │ outbound long polling
     ▼
PocketPilot on laptop ──> Claude Code (`claude -p` + PermissionRequest hook)
     │                 └─> Codex (`codex app-server` JSON-RPC)
     ▼
Loopback approval bridge (127.0.0.1)
```

For the full component diagram and sequence flows (turns, approvals, and session handoff), see [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

- **Claude Code** runs one turn with `claude -p`, resumes with `--resume <session-id>`, and uses a generated settings file to install a `PermissionRequest` hook.
- **Codex** runs through `codex app-server` over stdio with `on-request` approvals and `workspace-write` sandboxing.
- If nobody answers before `APPROVAL_TIMEOUT_SEC`, the request is denied.
- Session IDs and working directories are stored in `.data/state.json`.

## Security and privacy

- Only the configured Telegram chat and user ID are accepted.
- The approval bridge binds to `127.0.0.1` only.
- Approval requests are per tool call; there is no auto-approve mode.
- `ALLOWED_ROOTS` limits which directories can be opened.
- Telegram stores bot chats in its cloud; avoid sending secrets in prompts.
- Keep `--dangerously-skip-permissions`, Codex `never`, and `danger-full-access` disabled.

## Limitations

- PocketPilot owns its sessions. It can move a Claude or Codex session between Telegram and a PC terminal with `/pc` and `/to-telegram` (or the Codex `to-telegram` skill), but it cannot take over a Claude or Codex TUI that is still running without that handoff.
- Claude `AskUserQuestion` and Codex `request_user_input` prompts are sent to Telegram as option buttons (or as a typed answer via **Type answer**). Codex secret questions (`isSecret`) are left unanswered because Telegram stores chats in its cloud.
- The laptop must stay powered on and connected; locking the screen is fine.
- If Codex reports a 503 or unavailable model, set `CODEX_MODEL` in `.env` to a model your account or provider offers.

## FAQ

**Can I approve Claude Code tool calls from my phone?**
Yes. PocketPilot sends each gated tool call to Telegram with Approve and Deny buttons and waits for your choice.

**Does it work with Codex too?**
Yes. Codex sessions use `codex app-server` and show the same approvals and live activity in Telegram.

**Do I need a public server, VPN, or port forwarding?**
No. The laptop makes outbound requests to Telegram. Only the phone needs network access to Telegram.

**Does it work outside my home Wi-Fi?**
Yes. As long as the laptop is online and the bot is running, you can control it from anywhere.

**Can I use my existing Claude Code and Codex logins?**
Yes. PocketPilot uses the installed CLIs and their existing logins. It does not use Anthropic or OpenAI remote-control relays.

**Can I resume an earlier conversation?**
Yes. Use `/attach` to list saved Claude Code and Codex sessions and continue one.

## Troubleshooting

- **Pair prints no IDs** — send a private message to the bot, not a group message.
- **Bot does not reply** — check the console for `Telegram polling failed`. Remove any active webhook if Telegram reports one.
- **Claude never asks for approval** — start the session through PocketPilot rather than an unrelated terminal session.
- **Codex fails immediately** — check the logged error for authentication, model availability, or workspace issues.

## Development

```bash
dotnet build PocketPilot.sln
dotnet run
```

The solution file is `PocketPilot.sln`; the project targets `net10.0` and builds on Windows, Linux, and macOS. Launchers are provided for both shells:

- `scripts/start-pocketpilot.cmd` / `scripts/pair.cmd` (Windows)
- `scripts/start-pocketpilot.sh` / `scripts/pair.sh` (Linux and macOS)

## License

MIT. See [LICENSE](LICENSE).
