# PocketPilot

Drive local **Claude Code** and **Codex** sessions from Telegram: send the next instruction, read the reply, and tap **Approve** or **Deny** when a tool needs permission.

No server to host and no inbound port to open. The app runs on the laptop and makes outbound requests to Telegram, so it works from any network on the phone, not just the same Wi-Fi. It does not use Anthropic's or OpenAI's Remote Control relays.

## Requirements

- Windows with the .NET 10 SDK (the project targets `net10.0`)
- `claude` and `codex` installed and already logged in on the laptop
- A free Telegram bot from [@BotFather](https://t.me/BotFather)

## Setup

1. Create a bot in BotFather and copy its token.

2. Configure:

   ```powershell
   Copy-Item .env.example .env
   ```

   Put the token in `TELEGRAM_BOT_TOKEN`, and set `ALLOWED_ROOTS` to the folder holding your projects (for example `E:\Projects`).

3. Find your Telegram IDs. Start the pairing helper, then send any message to your new bot from your phone:

   ```powershell
   dotnet run -- pair
   ```

   It prints two lines:

   ```text
   TELEGRAM_ALLOWED_CHAT_ID=123456789
   TELEGRAM_ALLOWED_USER_ID=123456789
   ```

   Copy them into `.env`. Only this chat and this user can see or answer requests.

4. Start PocketPilot:

   ```powershell
   dotnet run
   ```

   Or build once and use the launcher:

   ```powershell
   dotnet publish -c Release -o publish
   .\publish\PocketPilot.exe
   ```

   The approval bridge listens on `127.0.0.1:8787` only, and the bot starts polling Telegram.

5. In the Telegram chat with your bot:

   ```text
   /new claude E:\Projects\my-app
   ```

   Then send a normal message. When Claude wants to run a gated tool, a message with **Approve** / **Deny** buttons appears. The same works with:

   ```text
   /new codex E:\Projects\my-app
   ```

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
| `/help` | Show the commands |

Anything that is not a command is sent to the active session as the next user message.

## Buttons

Send `/start` or `/menu` once to put a persistent menu at the bottom of the chat:

- **New** — pick Claude or Codex, then pick a project folder from the allowed roots
- **Sessions** — tap a session to switch to it
- **Attach** — tap a saved conversation to resume it
- **Status** — show the active session
- **Stop** — stop the current turn
- **Help** — show the menu help

The slash commands still work; the buttons are shortcuts for them.

## Live activity

While a turn runs, a separate **Activity** message shows a compact terminal-style trace: commands being run, files being edited, thinking, approval waits, exit status, and a short tail of command output. It updates in place instead of sending a message for every event, so the chat does not flood.

- At most one message/edit per chat every 1.1 seconds, enforced across the whole bot
- Activity is edited at most every 2.5 seconds
- Activity keeps only the latest 3,600 characters; streamed replies are split at 3,800 characters
- Assistant text still streams separately, so the final answer is easy to read

## Resuming existing sessions

`/attach` with no arguments scans Claude Code transcripts under `~/.claude/projects` and Codex threads through `codex app-server`, then shows recent conversations whose project directories are inside `ALLOWED_ROOTS`.

To continue one, send `/attach <id>` (or `/attach claude <id>` / `/attach codex <id>`). PocketPilot creates a session pointing at that saved conversation; the next message resumes it with `claude --resume` or Codex `thread/resume`, preserving the prior history.

This works for conversations whose previous process has ended. Stop or close the terminal session before attaching so two processes do not write to the same conversation.

## How it works

- **Claude Code** runs as `claude -p` for each message and resumes with `--resume <session-id>`. A generated settings file adds a `PermissionRequest` hook (a local `PocketPilot.exe hook` call) that posts the pending tool call to the loopback bridge and waits for the Telegram decision.
- **Codex** runs through `codex app-server` over stdio. PocketPilot starts or resumes a thread with `on-request` approvals and `workspace-write` sandboxing, and answers the app-server's approval requests with the Telegram decision.
- If nobody answers before `APPROVAL_TIMEOUT_SEC`, the request is denied. If the bot is stopped or the hook cannot reach the bridge, Claude's non-interactive run denies the tool rather than allowing it.
- Session IDs and the working directory are saved in `.data/state.json`, so sessions can be resumed after a restart.

## Security notes

- Only the configured chat and user ID are accepted. A leaked bot token alone cannot approve a request.
- The bridge binds to loopback only; approval traffic between Claude and PocketPilot never leaves the laptop.
- Telegram stores the bot chat in its cloud. Treat approval messages as visible to Telegram, and avoid putting secrets in prompts.
- Approval is per tool call; there is no auto-approve mode. Keep `--dangerously-skip-permissions`, Codex `never`, and `danger-full-access` off.
- `ALLOWED_ROOTS` restricts which directories `/new` can open.

## Limitations

- The bot owns its sessions. It can resume saved conversations with `/attach`, but it cannot take over a Claude or Codex TUI that is still running in a terminal.
- Structured question prompts (`AskUserQuestion` for Claude, `request_user_input` for Codex) cannot be answered with buttons. Claude is told to ask in plain text; Codex receives a blank answer.
- The laptop must stay powered on and connected; locking the screen is fine.
- If Codex reports a 503 or unavailable model for its default, set `CODEX_MODEL` in `.env` to a model your account/provider offers.

## Troubleshooting

- **Pair prints no IDs**: make sure you sent a private message to the bot, not a message in a group.
- **Bot does not reply**: check the console for `Telegram polling failed`. If Telegram says another webhook is active, remove it in BotFather or with `curl "https://api.telegram.org/bot<TOKEN>/deleteWebhook"`.
- **Claude never asks for approval**: the session must be started through PocketPilot (or another process using the generated `claude-settings.json`), not an unrelated terminal session.
- **Codex session fails immediately**: check the logged Codex error for authentication, model availability, or workspace issues.

## License

MIT. See [LICENSE](LICENSE).
