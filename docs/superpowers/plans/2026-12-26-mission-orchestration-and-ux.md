# PocketPilot implementation plan for orchestration and desktop UX

**Status** In progress · **Next** Review decisions, acceptance criteria and recovery · **First usable release** Phase 5

One mission owns a user goal, the work required to achieve it, the evidence behind the result and the final decision. A user opening any mission should immediately see what is happening, what needs their attention and which changes have been verified.

## How to use this plan

1. Start with the first unchecked phase. Create its feature branch from the last merged phase. Use small, compiling commits and keep incomplete experiences behind a local feature flag.
2. Complete the runtime and UI checkboxes together. Run the phase demo and the applicable checks below. Record the commit, evidence and any deferred items under the phase before marking it complete.
3. Keep the existing desktop and IPC entry points usable until their replacements pass the same workflows. A flag rollback must preserve mission history and existing sessions.

## Why start here

Today [AgentsPane](../../../apps/desktop/src/components/AgentsPane.tsx) launches an implementer and tester together. [TaskCoordinator](../../../src/PocketPilot.Runtime/Orchestration/TaskCoordinator.cs) returns launched sessions and turns. With separate worktrees, the tester can finish without ever seeing the implementation. [VillageService](../../../src/PocketPilot.Runtime/Orchestration/VillageService.cs) routes specialists separately, while [PocketPilotRuntime](../../../src/PocketPilot.Runtime/PocketPilotRuntime.cs) already checkpoints ordered workflows.

**First release demo** Ask for a small feature. A worker implements it while a tester prepares cases. PocketPilot combines the changes, runs tests on the combined revision, gets an independent review and presents the diff for approval. Restart the runtime halfway through and finish without duplicating work or touching unrelated edits.

## Shared architecture and interaction rules

- Keep scheduling, persistence, Git, permissions, verification and provider calls in .NET 10. React renders runtime state through the existing Electron bridge and local NDJSON IPC. No new hosted service, inbound port or required account.
- Add contracts in `src/PocketPilot.Contracts`, orchestration services under `src/PocketPilot.Runtime/Orchestration`, and migrations under `Persistence`. Extend `IRuntimeClient`, both IPC endpoints, JSON registration, desktop types and Zustand together.
- Persist mission ID, workspace, goal, acceptance criteria, plan version, base commit, mode, budget and state. A task has dependencies, role, write scope and required checks. Each attempt links provider, model, session, turn, worktree, inputs, actual usage, outputs and failure reason. Keep evidence and decisions tied to a specific revision.
- Use a durable event sequence per mission. Load a snapshot on open, apply newer events once and fetch another snapshot on gaps. Never infer completion from a closed stream or an agent's final message.
- Route all decisions through `ApprovalManager`. First resolution wins across surfaces. Timeouts deny. Mask secret inputs, exclude secrets from logs and handoffs, and keep raw diffs and transcripts off remote channels. Worktrees separate files but do not sandbox commands.
- Keep defaults simple. Show a checklist before a graph, summaries before logs, and one obvious next action. Show completed task counts instead of speculative percentages. Preserve keyboard focus, draft text and scroll position when switching missions.

## Implementation phases

### [ ] 1. Mission records and design system — `F-mission-foundation`

- [x] Define mission, task, attempt, dependency and evidence DTOs. Add SQLite mission, task, attempt and evidence tables with workspace/status and parent indexes.
- [x] Implement `missions.create`, `missions.list` and `missions.get` through runtime and IPC. Creation accepts an idempotency request ID. The focused persistence test covers list/get and reopen.
- [x] Add a regression test upgrading a populated database and retaining the existing mission row.
- [x] Wrap an existing session as a single-task mission without changing existing turns. Runtime and IPC regression coverage is in `MissionWrapSessionTests`.
- [x] Add semantic design tokens for dark, light, system and high-contrast themes, graphite surfaces, violet accent, focus and reduced motion. Desktop production build passed on this slice.
- [x] Build shared buttons, inputs, status labels, empty states and panels. Pair status colors with words and icons. Reused these in the Inbox.
- [x] Render mission/task status and the attempt activity timeline, with loading, disconnected, error and retry states.
- [x] Add a Missions sidebar entry, goal composer, workspace and Auto/Manual mode selection, mission creation, recent mission list, default implementer task, task start/retry/stop controls and persisted attempt progress.

**Implementation note** Auto dispatch starts with an explicit task. The runtime fills free slots for independent, explicitly scoped work in isolated checkouts. Manual mode waits for each start. Main-workspace runs and missions created before the concurrency migration retain one writer.

**Latest verification** Release build passed with 0 warnings and 0 errors. Full suite passed 173 tests with 3 platform skips. Desktop typecheck and production build passed. Live provider comparisons and usability studies remain outstanding.

**Current verification** After session wrapping, dispatch, Auto/Manual scheduling, cancellation and recovery reconciliation changes, `dotnet build PocketPilot.sln -c Release -m:1 /nodeReuse:false` passed with 0 warnings and 0 errors, `dotnet test PocketPilot.sln -c Release --no-build -m:1 /nodeReuse:false` passed 90 tests with 3 skipped, and desktop typecheck plus production build passed. The desktop checks cover the Missions screen with task controls and attempt timeline.

**Latest verification** After adding completed-turn recovery reconciliation, session-wrap migration coverage and local diff inspection, the Release solution build passed with 0 warnings and 0 errors, all 91 tests passed with 3 skipped, and desktop typecheck plus production build passed.

**Exit demo** Create a mission twice with the same request ID, restart and reopen one persisted mission. Existing chats still open. Navigate the new view entirely by keyboard.

### [ ] 2. Scheduler and desktop shell — `F-mission-scheduler`

- [x] Add dependency graph validation and ready-task selection primitives with tests for missing dependencies, cycles and blocked tasks.
- [x] Enforce that newly added task dependencies refer to tasks in the same mission. Validate the candidate graph before committing the task insert.
- [x] Enforce graph validation before task inserts. Schedule ready tasks sequentially in Auto mode with a transactional one-writer guard. Dependent tasks reuse the mission worktree.
- [x] Persist attempts before dispatch. Support cancel, explicit retry after failure/cancellation, and startup reconciliation for completed, interrupted, or pre-turn attempts.
- [x] Add pause and resume operations. Pause lets the current task finish and holds subsequent Auto tasks. Resume schedules the next ready task.
- [x] Configure one to four workers, with a default of one, and deliver durable mission events by cursor polling.
  - [x] Add an incremental `missions.events` cursor API with duplicate-safe sequence ordering and snapshot resynchronization when a cursor is invalid.
  - [x] Persist per-mission ordered events and load them in mission snapshots.
  - [x] Render persisted mission events in the Missions view.
  - [x] Persist terminal attempt and startup-recovery events in the same SQLite transaction as their state transitions.
  - [x] Refresh mission snapshots while work is running so newly persisted events appear without duplicate timeline entries.
  - [x] Add incremental since-sequence delivery and explicit gap recovery, with duplicate-safe UI application and snapshot reload when a cursor is invalid.
- [x] Add Home, Missions, Inbox and Agents as the primary navigation. Keep Village, Usage, Connections and Plugins under Tools.
- [x] Group missions by project in collapsible workspace sections.
- [ ] Complete the remaining navigation/layout migration.
- [x] Keep the resizable sidebar, center workspace and bottom terminal in the desktop shell.
- [x] Make the contextual inspector available as a dismissible, keyboard-operable drawer on narrow windows.
- [x] Remember sidebar and inspector widths and Focus mode per workspace. Provide searchable commands in the desktop shell.

**Exit demo** Run two independent read tasks followed by a dependent task. Fail one, reconnect the desktop and verify the dependent task stays blocked. Retry only the failure. Cancel and confirm no more work starts.

**Latest scheduler verification** Release solution build passed with 0 warnings and 0 errors. All 92 tests passed with 3 platform skips. Desktop production build passed and typecheck passed from the UI agent's run.

**Current implementation verification** After integrating provider routing, durable mission event history and recovery, baseline capture, shared UI primitives, Home composer, project grouping, responsive inspector and candidate-linked verification evidence, `dotnet build PocketPilot.sln -c Release -m:1 /nodeReuse:false` passed with 0 warnings and errors. `dotnet test PocketPilot.sln -c Release --no-build -m:1 /nodeReuse:false` passed 116 tests with 3 symlink tests skipped. Desktop typecheck and production build passed. The offline mission fixture validator passed all 6 scenarios.

### [ ] 3. Mission workspace and provider selection — `F-mission-routing`

- [x] Add a first mission composer with workspace selection and explicit Auto/Manual scheduling mode.
- [x] Offer wrapping the active session into a mission, preserve its history and show confirmation in the Missions view.
- [x] Add a Home overview with recent sessions, project shortcuts and pending approval/question attention.
- [x] Build Home around one composer, recent work and urgent decisions. Provide a sample goal and a setup path for missing workspace or provider.
- [x] Route a task by role and allow an explicit registered-provider override before dispatch.
- [x] Introduce Overview, Plan, Changes and Review within each mission. Reuse `ChatPane`, `PlanPane` and `ReviewPane`. Keep the goal, current activity, blocker and next action visible. Distinguish queuing a message from interrupting an active turn.
- [ ] Combine Agents and Village into one specialist registry. Keep Village as an optional visualization. Map district charters to editable roles such as explorer, architect, implementer, tester, reviewer and integrator.
  - [x] Add a shared district-backed specialist registry with editable roles and charters.
- [ ] Ship Solo and configurable Team templates first. Filter providers by capability, permissions, availability and reported limits. Persist full assignments and explain them before launch. Never silently switch to an unapproved provider.
  - [x] Explain provider selection and reject known unavailable or exhausted providers. Adapter capability and permission metadata remain incomplete.

**Exit demo** Start a solo request from Home, then preview a team mission and override the reviewer. Simulate a missing provider and show a usable alternative without losing the draft.

### [ ] 4. Isolated execution and live progress — `F-mission-worktrees`

- [x] Create a dedicated mission worktree for the first task and reuse it for sequential tasks so dependency changes are visible. Preserve the user's main checkout. Explicitly selected main-workspace execution stays consistent across the mission.
- [x] Pin a base commit and record pre-existing edits. Explain excluded local changes in the mission view. Keep the single-writer fallback explicit if Git isolation is unavailable.
- [x] Let the user choose isolated worktree or main-workspace execution before the first task, then lock that target for the mission.
- [x] Serialize overlapping or unspecified write scopes. Report unexpected changed paths after execution and preserve the task worktrees on failure.
  - [x] Show normalized write-scope overlaps between independent tasks in the planning inspector, identify both tasks and affected paths, and explain that dependency-ordered tasks are exempt.
- [x] Display captured per-attempt changed-file manifests in the task inspector, including status and available line counts.
- [x] Capture changed files, including new files, and create a separate integration candidate. Stop on competing paths and show the tasks, file and recovery instructions.
    - [x] Persist changed-file manifests per attempt and expose them in the task inspector, including staged-only changes and unknown line counts for untracked files.
    - [x] Build a separate candidate worktree from the pinned mission baseline and copy the serialized task output into it, preserving the main checkout and original task worktree. Candidate builds are serialized per mission and concurrent requests reuse one ready candidate.
    - [x] Block main-workspace candidate creation when attempt paths overlap pre-existing dirty paths, preserving the checkout and showing a recovery message.
    - [x] Convert persisted `Preparing` candidates to a recoverable `Blocked` state with a durable event after runtime restart.
    - [x] Apply successful per-task outputs in dependency order. Independent tasks that edit the same file block assembly. Retries use fresh worktrees in parallel missions and keep previous attempts for inspection.
- [x] Add a live mission/task list, polling attempt activity, task start/stop/retry controls and a keyboard-operable diff summary inspection action.
- [x] Select tasks in the dependency graph and inspect files, elapsed time and reported usage. Missing usage remains unknown.

**Integration behavior** Parallel missions apply whole files from the successful attempt for each task. Conflicts require a revised dependency or path split. Sequential missions continue to share one worktree.

**Exit demo** Combine two independent edits. Introduce a same-file conflict and show that integration pauses, both results remain available and the user's checkout is unchanged.

### [ ] 5. Verified review and approval — `F-mission-verification`

- [x] Persist candidate-linked check evidence with command, working directory, status, exit code, timestamps and output fields. Runtime/IPC recording computes candidate identity from execution target, Git revision, diff and changed file contents. Prior-candidate results appear stale. Commands and output are redacted and output is capped at 8,192 characters. Manual evidence remains available alongside prepared-check execution.
- [x] Add policy-controlled check execution after candidate integration and retain manual checks as an explicit path. Execution requires a user click and an exact match with a task's prepared check command.
- [x] Separate preparing tests from running them. Require integration before final checks. Provide a prepared check list and actual check runner. Distinguish passed, failed, skipped and unrun checks. Commands run in the candidate directory without a shell, with a 600-second maximum and output capped/redacted before persistence. Windows batch files and known shell executables are rejected. Use a native executable for checks such as npm.
- [x] Recover candidate assembly interrupted by a runtime restart. Concurrent candidate requests reuse a ready candidate and do not create orphan worktrees.
- [x] Remove secret-bearing environment variables from check subprocesses while preserving `PATH` and ordinary build variables.
- [x] Cancel a prepared check by operation ID while the local IPC connection remains available for status requests. Reject stale candidate IDs before launch.
- [ ] Give the independent reviewer the actual base-to-candidate diff and acceptance criteria. Include committed and new files. Page large diffs and disclose incomplete coverage. Separate findings from automated check results.
  - [x] Supply bounded base and candidate contents, acceptance checks and explicit coverage disclosure to a different provider. Page candidate contents and expose a review page selector.
  - [x] Review a candidate in the Review tab with task ownership, verification summary, bounded unified overview and per-file Monaco diffs in unified or side-by-side mode.
- [ ] Provide file grouping by task, unified and side-by-side diffs, inline feedback, severity filters and a verification summary. Request targeted fixes. Changing the candidate invalidates affected evidence and prior approval.
  - [x] Persist candidate-scoped inline findings with severity filters and line navigation.
- [ ] Route decisions through the shared Inbox. Show reason, scope, consequences and expiry. Reconcile desktop, CLI and enabled messaging surfaces immediately. Recheck the destination before applying approved changes. Keep push and PR creation separate.
  - [x] Request candidate review through the shared Inbox after passing checks. Recheck the candidate when resolving and discard stale decisions. Require a fresh authorization for explicit local application, recheck the candidate and clean destination, and consume authorization after applying.

**Release gate** Run the first release demo above. Prove a failed test prevents completion, a stale approval cannot apply a changed candidate and competing approval responses resolve once. Preview checkpoint restoration before making changes.

**Latest verification** `dotnet build PocketPilot.sln -c Release -m:1 /nodeReuse:false` passed with 0 warnings and 0 errors. `dotnet test PocketPilot.sln -c Release --no-build -m:1 /nodeReuse:false` passed 173 tests with 3 platform skips. The tests used a short workspace temp directory and bounded Git repository discovery so local IPC tests could run in this environment. Desktop typecheck and production build passed.

### [ ] 6. Shared context and recovery — `F-agent-handoffs`

- [ ] Store project conventions, mission decisions and task findings separately. Scope retrieval to the current workspace and dependencies. Include source references, freshness and size limits. Let users inspect, correct and remove retained context.
  - [x] Persist scoped conventions, decisions and findings with source, expiry, inspection and correction.
- [ ] Support structured messages for contracts, questions, blockers, ownership transfers and review findings. Deduplicate messages and summarize long exchanges. Show a chronological replay and a concise Away Mode digest.
- [ ] Classify failures. Retry transient operations with backoff. Route build failures to the responsible task with diagnostics. Default to two repair attempts per task, stop repeated identical failures and ask for direction. Never automatically replay an uncertain external action.
  - [x] Classify failed turns, cap repair attempts and surface task ownership for failed checks. Automatic safe transient retries remain open.

**Exit demo** Interrupt a writer, recover its completed work, deliver one targeted repair request and show why the run stopped after the retry limit.

### [ ] 7. Budgets and autonomous planning — `F-mission-autopilot`

- [x] Show mission totals and per-attempt reported usage in Usage and retain provider limits and reset windows. Unknown usage stays unknown.
- [x] Enforce dispatch limits on turns and elapsed time alongside the worker limit.
- [ ] Have a planner propose tasks, dependencies, file ownership, checks and estimated effort. Validate proposals deterministically. Preview the plan and allow editing before launch. Preserve completed tasks when replanning and require approval for scope or permission expansion.
  - [x] Preview and edit deterministic Solo and Team proposals. Apply explicitly with sequence validation and scope approval.
- [ ] Add Auto for choosing Solo or Team, Debate for bounded independent proposals, and Autopilot for running an approved plan through verification. Keep extra model calls opt-in until evaluation supports changing defaults.
  - [x] Add explicit Debate and Autopilot controls, bounded read-only proposals and fingerprint-bound plan approval.
- [ ] Show budget warnings before further dispatch. At exhaustion, pause with choices to wait, reduce scope or select an allowed provider. Keep provider policy and approval rules intact.

**Exit demo** A small edit chooses one worker. A multi-component feature proposes a dependency graph. Simulate exhausted quota and missing usage data. Confirm the scheduler explains its choice and respects configured limits.

### [ ] 8. Developer workspace and polish — `F-workspace-polish`

- [ ] Add Focus mode, a cross-mission board, split editor, file tree, terminal, Git tools and attachment previews using existing Monaco and xterm.js integrations. Restore layouts without duplicating terminal processes.
  - [x] Restore workspace panel widths and provide Focus mode.
  - [x] Add a cross-mission board with workspace and status filters.
- [ ] Add quick file search, mission switching and shortcuts for Inbox, Review and inspectors. Respect platform conventions and editor bindings. Bundle low-priority notifications and preserve urgent decisions.
  - [x] Add keyboard file search and mission switching with bounded workspace traversal.
  - [x] Add an accessible Ctrl/Cmd+K command palette for core views and workspace search. It ignores typing targets, supports keyboard navigation, Escape, and focus return.
- [ ] Audit text contrast, focus order, screen reader labels, reduced motion, zoom and narrow layouts against WCAG 2.2 AA. Virtualize long timelines. Test large diffs, many missions, no Git, missing providers and disconnected runtime.

**Exit demo** Complete a mission and inspect its changes by keyboard alone. Switch projects, return and confirm drafts, selections and panels are restored.

### [ ] 9. Comparative evaluation and rollout — `F-mission-evaluation`

- [x] Add offline manifest fixtures for a simple edit, multi-layer feature, conflicting edits, failing checks, interruption and provider exhaustion. Add a validator that checks the fixture pack without executing provider commands.
- [x] Run all six scripted scenarios in disposable Git repositories. This simulates provider writes and check outcomes offline.
- [ ] Collect comparable baseline results using live runtime runs.
  - [x] Add an opt-in engine evaluation harness with explicit cost acknowledgment and bounded dispatch. Live baseline runs remain pending.
- [ ] Compare existing PocketPilot, the new engine and standalone providers on matched revisions, instructions, model settings and budgets. Repeat runs. Score blinded diffs and independent checks. Report failures, sample size, median duration, human interventions and comparable usage per successful task.
  - [x] Add an offline comparison reporter with matched runs, failure counts and unknown usage handling.
- [ ] Test first-time and returning users on starting work, locating blockers, resolving approvals and reviewing changes. Record completion rates and time without coaching.
- [ ] Roll out behind an opt-in flag, then widen only after the gates below pass. Retain the legacy path until migration and rollback have been exercised.
  - [x] Gate the planner with an opt-in flag and retain manual mission controls for rollback.

**Proposed targets, pending baseline measurements**

| Measure | Target |
| --- | --- |
| Verified task success | At least 90% on the agreed suite |
| Parallelizable tasks | 30% lower median duration at comparable quality |
| Comparable token usage | 25% lower per successful task |
| Covered interruption cases | All recover safely or pause with an actionable explanation |
| False success, lost edits, unauthorized changes | Zero in release tests |
| Usability | 90% completion, start within 10 seconds, identify a blocker within 5 seconds |
| Responsiveness | Local controls respond within 100ms at the 95th percentile |

## Checks before each implementation commit

Run focused regression tests while iterating. After the final change, run the following from the repository root. Stop on a failed prerequisite. Run desktop checks for UI changes.

```powershell
dotnet build PocketPilot.sln -c Release
dotnet test PocketPilot.sln -c Release --no-build
Push-Location apps/desktop
npm.cmd run typecheck
npm.cmd run build
Pop-Location
```

Record the exact checks, exit codes, manual demo observations, skipped work and next unchecked item. Keep live provider benchmarks separate from routine development checks and run them only within an agreed budget.
