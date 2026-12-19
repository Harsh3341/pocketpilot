# PocketPilot Architecture

PocketPilot is a single .NET process that bridges **Telegram** (phone) and local **coding-agent CLIs** (`claude`, `codex`) running on your machine. It never accepts inbound connections from the internet: the laptop only polls Telegram over outbound HTTPS, and the local approval bridge binds to `127.0.0.1`.

## Components

```mermaid
flowchart LR
    Phone["Telegram app (phone)"]

    subgraph Laptop["Laptop (host or Docker container)"]
        subgraph Bot["PocketPilot process"]
            AgentBot["AgentBot<br/>polls updates, routes commands/buttons,<br/>runs turns per session"]
            Streamer["TelegramStreamer + ActivityFeed<br/>rate-limited message edits"]
            ClaudeEngine["ClaudeEngine<br/>spawns claude -p --output-format stream-json"]
            CodexEngine["CodexEngine + CodexRpcClient<br/>stdio JSON-RPC to codex app-server"]
            Broker["ApprovalBroker<br/>pending requests -> inline buttons,<br/>denies on timeout / stop"]
            Server["ApprovalServer (HTTP 127.0.0.1:8787)<br/>POST /approval, POST /handoff, GET /health"]
            Store["SessionStore<br/>.data/state.json"]
            Launcher["TerminalLauncher<br/>opens terminal for /pc"]
        end

        ClaudeCLI["claude CLI<br/>claude -p --resume &lt;id&gt;<br/>+ generated .data/claude-settings.json"]
        Hook["PocketPilot hook shim<br/>PermissionRequest hook"]
        CodexProc["codex app-server<br/>on-request approvals, workspace-write"]
        Transcripts[("~/.claude/projects/*.jsonl<br/>Claude transcripts")]
        StateFiles[("data dir<br/>state.json, claude-settings.json")]
        PCClaude["PC terminal<br/>claude --resume &lt;id&gt; / codex resume &lt;id&gt;"]
        SlashCmd[("~/.claude/commands/to-telegram.md<br/>~/.codex/skills/to-telegram/SKILL.md<br/>installed by bot on start")]
    end

    TelegramAPI["Telegram Bot API<br/>api.telegram.org (outbound HTTPS)"]

    Phone <-->|"chat + button taps"| TelegramAPI
    TelegramAPI <-->|"long polling getUpdates / sendMessage"| AgentBot
    AgentBot --> Streamer --> TelegramAPI
    AgentBot --> Broker
    Broker -->|"button callbacks a:id / d:id"| AgentBot
    AgentBot --> ClaudeEngine
    AgentBot --> CodexEngine
    AgentBot --> Store
    Store --- StateFiles
    AgentBot --> Launcher --> PCClaude

    ClaudeEngine --> ClaudeCLI
    ClaudeCLI -->|"PermissionRequest hook"| Hook
    Hook -->|"POST /approval"| Server
    Server --> Broker
    Server -->|"POST /handoff"| AgentBot
    ClaudeEngine -->|"stream-json stdout"| AgentBot
    ClaudeCLI <--> Transcripts

    CodexEngine <-->|"JSON-RPC over stdio"| CodexProc
    CodexEngine --> Broker

    PCClaude --> SlashCmd
    SlashCmd -->|"runs PocketPilot handoff --port"| Hook
    Hook -->|"POST /handoff"| Server
```

**Trust boundaries**

- Only the configured `TELEGRAM_ALLOWED_CHAT_ID` and `TELEGRAM_ALLOWED_USER_ID` are accepted; all other messages and button presses are ignored.
- The HTTP bridge listens on `127.0.0.1:{APPROVAL_PORT}` (default `8787`) only.
- Project paths are validated against `ALLOWED_ROOTS` before a session is created or attached.
- Approvals fail closed: timeout, `/stop`, bot shutdown, or a Telegram send failure all deny the tool call. There is no auto-approve mode.

## Claude turn and approval flow

```mermaid
sequenceDiagram
    actor User as Phone (Telegram)
    participant Bot as AgentBot
    participant Engine as ClaudeEngine
    participant Claude as claude CLI
    participant Hook as PocketPilot hook
    participant Server as ApprovalServer
    participant Broker as ApprovalBroker
    participant Store as SessionStore

    User->>Bot: text message (long-poll update)
    Bot->>Bot: check chat/user id, find active session
    Bot->>Engine: SendAsync(prompt)
    Engine->>Claude: spawn claude -p prompt --output-format stream-json --settings claude-settings.json [--resume id]
    Claude->>Hook: PermissionRequest hook (stdin JSON)
    Note over Hook: AskUserQuestion is routed to the broker,<br/>answered with option buttons or typed text
    Hook->>Server: POST /approval {cwd, tool_name, tool_input, session_id}
    Server->>Broker: RequestAsync(request)
    Broker->>User: approval message with Approve / Deny buttons
    Note over Broker: timeout (APPROVAL_TIMEOUT_SEC), /stop, or bot shutdown -> Deny
    User->>Bot: callback a:id or d:id
    Bot->>Broker: HandleCallbackAsync
    Broker->>Server: approval decision
    Server->>Hook: {decision: allow|deny}
    Hook->>Claude: hookSpecificOutput decision
    Claude-->>Engine: stream-json events (text, tool use, result)
    Engine->>Bot: append assistant text, activity lines
    Bot-->>User: TelegramStreamer reply + ActivityFeed trace
    Engine->>Store: save engineSessionId
```

The generated `.data/claude-settings.json` installs the hook command (`PocketPilot hook`) and passes `APPROVAL_PORT` in the environment. The hook makes a single blocking `POST /approval`; in print mode no output means the call is denied.

## Codex turn and approval flow

```mermaid
sequenceDiagram
    actor User as Phone (Telegram)
    participant Bot as AgentBot
    participant Engine as CodexEngine
    participant Codex as codex app-server
    participant Broker as ApprovalBroker

    User->>Bot: text message
    Bot->>Engine: SendAsync(prompt)
    Engine->>Codex: thread/start or thread/resume<br/>(approvalPolicy=on-request, sandbox=workspace-write)
    Engine->>Codex: turn/start {threadId, input}
    Codex-->>Engine: item/commandExecution/requestApproval<br/>fileChange / permissions / requestUserInput
    Engine->>Broker: RequestAsync(source=codex, tool, input)
    Broker->>User: approval message with Approve / Deny buttons
    User->>Bot: callback a:id or d:id
    Bot->>Broker: HandleCallbackAsync
    Broker->>Engine: ApprovalDecision
    Engine->>Codex: JSON-RPC response (accept / decline / granted permissions)
    Codex-->>Engine: notifications (deltas, command output, turn/completed)
    Engine->>Bot: stream text + activity
    Bot-->>User: TelegramStreamer reply + ActivityFeed trace
```

Codex runs one long-lived `codex app-server` child process per bot; the JSON-RPC client serializes requests and dispatches server-initiated approval requests to `CodexEngine.OnServerRequest`.

## Session state

`SessionStore` persists `.data/state.json` (written atomically via a temp file):

```text
BotState
└── chats: { <chatId>: ChatState }
    ├── activeId: short session id
    └── sessions: [ { id, engine: claude|codex, cwd, engineSessionId, title, createdAt } ]
```

Per-session runtime state (`SessionRuntime`) lives in memory inside `AgentBot` and holds the current turn/busy flag and for Claude the running `Process`.

## Handoff between Telegram and the PC

### Telegram → PC (`/pc` or `/desktop`)

```mermaid
sequenceDiagram
    actor User as Phone (Telegram)
    participant Bot as AgentBot
    participant Runtime as SessionRuntime
    participant Launcher as TerminalLauncher
    participant Terminal as PC terminal

    User->>Bot: /pc
    Bot->>Runtime: StopTurnAsync (stop running turn, if any)
    Bot->>Launcher: Launch(cwd, claudeBin, id) or LaunchCodex(cwd, codexBin, id)
    Launcher->>Terminal: wt / terminal / xterm running claude --resume id or codex resume id
    Bot->>Bot: remove session from chat, clear activeId, save state
    Bot->>User: "Opened session in a terminal on the PC ... /attach <id> to bring it back"
```

Claude sessions resume on the PC via `claude --resume <session-id>`; Codex sessions via `codex resume <thread-id>`.

### PC → Telegram (`/to-telegram`)

```mermaid
sequenceDiagram
    actor Dev as PC terminal (Claude or Codex)
    participant Slash as /to-telegram or Codex skill
    participant Shim as PocketPilot handoff shim
    participant Server as ApprovalServer
    participant Bot as AgentBot
    participant Reset as TerminalReset
    participant User as Phone (Telegram)

    Dev->>Slash: user runs /to-telegram or asks for the to-telegram skill
    Slash->>Shim: PocketPilot handoff --port 8787 [--codex]
    Shim->>Shim: resolve session id and agent pid (args, env, parent process)
    Shim->>Server: POST /handoff {sessionId, cwd, pid, engine?}
    Server->>Bot: AcceptPcHandoffAsync
    Bot->>Bot: validate id, ALLOWED_ROOTS, process alive, Codex thread exists
    Bot->>Reset: CloseProcess(pid), restore terminal modes
    Bot->>Bot: create/attach SessionRecord, set active, start seed turn
    Bot->>User: activity + reply (HANDOFF_SEED_MESSAGE, default "hi continuing from here")
    Server->>Shim: {ok: true}
```

The slash command file `~/.claude/commands/to-telegram.md` and the Codex skill `~/.codex/skills/to-telegram/SKILL.md` are installed on bot start (user-owned files without the PocketPilot marker are left untouched). The bot and the PC terminal must be on the same machine, and `/pc` is unavailable inside Docker because it needs to open a terminal on the host.

## Process entry points

`Program.cs` dispatches on argv:

| Args | Mode |
| --- | --- |
| *(none)* | Long-running bot: config, Telegram client, broker, store, engines, approval server, `AgentBot.RunAsync` |
| `pair` | Prints `TELEGRAM_ALLOWED_CHAT_ID` / `TELEGRAM_ALLOWED_USER_ID` from the next incoming DM |
| `hook` | Claude `PermissionRequest` shim (stdin → `POST /approval` → stdout decision) |
| `handoff [--port N] [--codex] [--session ID] [--cwd DIR] [--pid PID]` | PC → Telegram shim (`POST /handoff`) for Claude and Codex |
| `reset-tty` | Helper used by the handoff flow to restore terminal modes |
