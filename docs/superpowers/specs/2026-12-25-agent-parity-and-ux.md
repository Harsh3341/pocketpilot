# Claude Code and Codex parity: product design

## Goal

Make PocketPilot the local-first desktop home for Claude Code and Codex workflows. Users should be able to plan, implement, inspect, recover, extend, and automate agent work from one app while keeping each provider's own capabilities and behavior visible.

Parity means supporting the useful workflows that both providers expose where their local interfaces allow it. It does not mean pretending provider-specific capabilities are identical or reproducing hosted cloud products inside a local runtime.

## Implementation handoff

Current branch: `F-agent-workbench`.

Completed feature commits:

- `34cae7f` — persistent provider-aware Plan/Build mode, editable per-session checklist, and Review workspace.
- `306003c` — import GitHub PR review summaries and inline comments, select feedback, and send it to the active agent.

Release .NET build, desktop typecheck, and desktop production build passed after both features. Tests have not been run. Feature changes are committed; this handoff note is the only current working-tree change.

Next work starts with **Phase 3: recovery and parallel work**. Inspect the existing Agents pane and worktree APIs. The UI currently removes worktrees with `force: true`; change that to a confirmed, non-forced removal and surface dirty-state errors. Then add durable checkpoints with selected-file restore, followed by configurable agent roles and a visible run-progress/integration board. Keep each feature in its own compiling commit.

Project constraint: do not include the two reviewed repository names in code, documentation, branch names, or commit messages.

## Consolidated product direction

Combine a unified control plane for existing local agents with a flexible agent development environment that supports split panes, focused diff feedback, task integrations, and multi-agent workspaces. PocketPilot should build on its existing local runtime, cross-surface approvals, SQLite persistence, worktrees, skills, and optional messaging control.

The product should have three connected surfaces:

1. **Workbench** — a fast desktop workspace for chatting with agents, viewing files and diffs, using terminals, planning tasks, and managing worktrees.
2. **Control plane** — one durable task/session model with provider-aware controls, agent handoff, parallel work, approvals, and recoverable progress.
3. **Remote companion** — a browser/mobile client that can inspect the same tasks and resolve approvals when paired to a user-owned PocketPilot runtime. Remote access must be explicitly paired and authenticated; the local-only Named Pipe / Unix socket must not become a public endpoint.

Keep local execution and BYO provider accounts as the default. Remote hosts can be a later opt-in deployment target, but hosted execution should not be required for core functionality.

## Current foundation

The repository already includes:

- Claude Code, Codex app-server, and ACP provider sessions with streaming, cancellation, approvals, questions, model selection, usage data, and session resume.
- Workspaces, file browsing/editing, Git status/diff, terminals, and worktrees.
- Cross-agent review, parallel agent teams, reusable skills, plugin packages, and resumable multi-step workflows.
- Permission modes, local IPC, encrypted credential storage, and optional Telegram, Discord, and Slack control.

## Feature target

### Shared core workflows

1. **Plan before edits**: a first-class Plan mode with a persistent, editable task plan; explicit transition to implementation; progress and verification status per step.
2. **Review changes**: a review queue with findings grouped by severity and file, inline comments, one-click return to the agent, and a final diff/verification summary.
3. **Recover and branch work**: durable checkpoints, named snapshots, fork from a prior turn, restore selected files or a whole checkpoint, and worktree cleanup with clear dirty-state protection.
4. **Context and reusable workflows**: manage project instructions (`AGENTS.md`, `CLAUDE.md`), skills, MCP connections, hooks, and provider settings with scope and source shown.
5. **Long-running work**: background runs, resumable tasks, pause/steer/stop controls, scheduled or event-triggered workflows, and notifications with approval actions.
6. **Agent collaboration**: named specialist agents, task assignment, independent worktrees, progress/status, and a reviewable integration step.
7. **Operational visibility**: per-turn tool/activity timeline, changed files, command output, token/usage information, permission state, and clear provider/runtime errors.
8. **Chat and terminal continuity**: expose a provider session in the chat UI or raw terminal and make the handoff discoverable without losing the provider's session context.
9. **Git completion loop**: stage selected files, draft commit messages, commit, push, create a pull request, and feed CI or review feedback into the existing task.
10. **Rich workspace tools**: split panes, image/PDF/Markdown preview, drag files and images into the composer, and a jump-anywhere switcher for workspaces, sessions, and panels.

### Provider-aware behavior

- Keep Claude-specific and Codex-specific settings and capabilities in a provider details area. Only show controls the installed CLI/app-server actually supports.
- Discover model catalogs, reasoning levels, permission options, skills, and MCP configuration from provider interfaces or local configuration where possible; avoid hard-coded catalogs when discovery is available.
- Route shared features through PocketPilot contracts, with provider adapters implementing what they can and returning explicit unsupported status for the rest.
- Treat hooks and extensions as executable code: show origin, scope, permissions, and enablement before activation.

### Optional ecosystem capabilities

- Add GitHub and issue-tracker task sources through optional connectors, starting with GitHub and one issue tracker. Each integration should create a local task/session rather than move the agent runtime to a hosted service.
- Add schedule and event triggers on the local runtime first. External webhook triggers require an explicitly configured reachable endpoint or a user-owned relay; never silently expose a listener.
- Consider browser design inspection, voice dictation, and mobile simulator control as later add-ons after core task/diff/remote flows are stable.

## UI/UX proposal

### Main shell

- **Left rail**: Workspaces, Inbox, Agents, Extensions, Usage, Connections, Settings.
- **Workspace sidebar**: project switcher, session list grouped by active/waiting/completed, quick new task, and filters for provider/status.
- **Center workspace**: tabs for Task, Files, Diff, Terminal, and Plan. Keep the conversation and agent activity in the Task view; allow Files/Diff/Terminal to sit beside it in resizable split panes.
- **Right inspector**: collapsible context containing changed files, task plan, approvals/questions, agent roster, and run details. Persist the chosen inspector section per workspace.
- **Bottom status bar**: active provider/model, permission mode, runtime connection, Git branch/dirty state, and usage.
- **Split layout**: let users split the center into task, editor, diff, terminal, or browser preview panes and restore layouts per workspace.

### New task composer

Use one composer with explicit controls for workspace, provider, model/reasoning, permission mode, and execution location (current workspace or new worktree). Offer task intent chips: **Ask**, **Plan**, **Build**, **Review**, and **Run workflow**. Attach files/images and mention workspace files or sessions. Keep permission mode visible beside Send.

### Task lifecycle

1. Start in Ask or Plan. Plan output appears as editable checklist steps in the inspector.
2. User selects **Start implementation**. Each step updates from queued to active to verified, and tool activity remains inspectable.
3. When edits finish, land on a Review state showing summary, checks, and file-by-file diff.
4. User can comment on a diff hunk and send the comments back as the next turn.
5. Provide **Keep**, **Restore checkpoint**, and **Open worktree** actions with a clear dirty-state preview.
6. Offer commit/push/PR actions from the reviewed diff, then attach CI failures and PR comments to the same task for targeted fixes.

### Safety and recovery

- Show every approval as an action card with command/file scope, working directory, reason, and provider.
- Make permission changes explicit and session-scoped by default. Show a persistent visual indicator when broader access is active.
- Before restoring or removing a worktree, show the affected files and whether uncommitted work will be lost.
- Display MCP servers, hooks, and plugins with trust/source labels and an inspect-before-enable flow.

### Visual direction

Keep the existing dark neutral palette, but use consistent semantic colors: blue for planning, green for completed/verified, amber for waiting/approval, red for failure or destructive actions, and muted gray for idle. Increase hierarchy and spacing in the main task surface; reserve compact density for logs and metadata. Use text labels with icons for permission and provider state rather than color alone.

## Delivery sequence

### Phase 0: capability and task foundation

- Define provider capability discovery for models, reasoning, permission behavior, context/image support, session resume, and optional features.
- Normalize durable task, run, agent, approval, checkpoint, and workspace events without flattening provider-specific details.
- Add compatibility and migration rules for the existing SQLite store and IPC contracts.

### Phase 1: desktop workbench and shared task loop

- Persistent Plan mode and plan checklist.
- Unified Task / Diff / Review experience with inline diff comments.
- Task lifecycle summary and verification state.
- Provider capability reporting for settings currently assumed by the UI.
- Resizable split panes, drag-and-drop attachments, rich file previews, and a quick switcher.
- Chat-to-terminal handoff using existing provider session identifiers where supported.
- Improve the existing Git and worktree UI into a complete inspect, review, and safely clean up loop.

### Phase 2: Git shipping and task integrations

- Stage/commit/push and create pull requests from reviewed changes.
- Attach CI status, check failures, and PR review comments to a task and let the agent address focused feedback.
- Add optional GitHub and issue-tracker task intake with local execution.

### Phase 3: recovery and parallel work

- Checkpoints and restore/fork UX.
- Worktree lifecycle and integration review.
- Named agent profiles and task progress in Agents.
- Durable multi-agent task board with assignment, dependencies, results, and integration review.

### Phase 4: extensibility and automation

- MCP connection management and per-session tool visibility.
- Hooks and lifecycle event configuration.
- Scheduled/event workflow triggers and run history.
- Trust review and update UX for skills/plugins.

### Phase 5: remote companion

- Browser client paired directly with a user-owned PocketPilot runtime and showing the same durable state as desktop.
- Mobile-friendly approvals, questions, task status, chat steering, notifications, and safe disconnect/reconnect.
- Remote host support only behind an explicit trust and transport setup, with no implicit inbound port opening.

### Phase 6: advanced environment features

- Browser design inspection and preview workflows.
- Dictation and additional rich previews.
- Optional simulator or desktop automation integrations with visible permission boundaries.

## Acceptance criteria

- A user can create a task, plan it, implement it, review its diff, request changes, and resume it after restarting PocketPilot.
- The same shared workflow works with Claude and Codex where both provider interfaces support it; unsupported controls are clearly identified.
- Work can be isolated in a worktree, reviewed, and integrated without silently discarding uncommitted changes.
- Every approval, permission mode, extension, and automation has an inspectable scope and state.
- Desktop and paired remote clients observe and resolve the same task state without duplicating or losing provider sessions.
- Existing IPC, local-first, secret-handling, and fail-closed approval invariants remain intact.

