# Deterministic mission scenario fixtures

[`manifest.json`](manifest.json) defines a small, offline fixture pack for orchestration and recovery behavior. Its `fake` provider is scripted data. No model, network call, subscription quota, or live provider credential is involved.

## Scenarios

- `simple-edit` checks a single implementation task followed by a passing required check.
- `multi-layer-feature` checks a dependency chain across implementation, view, and test files.
- `conflicting-edits` provides two results for the same path and expects integration to pause while preserving both results.
- `failing-check` returns a nonzero required check and expects the mission to stay blocked.
- `interrupted-run` restarts after a turn is persisted and checks recovery without duplicate dispatch.
- `provider-exhausted` completes one task, reports zero remaining capacity, and expects later work to remain undispatched.

## Intended harness behavior

The manifest is fixture data, not a runner. A future harness should copy each `workspace.initialFiles` map into a newly created temporary directory, initialize a disposable Git repository and record its generated starting commit under `workspace.baseCommitLabel`, apply `workspace.preExistingChanges` where supplied, and remove only that temporary directory after the run. The fake provider should replay `scriptedProvider` entries in order and never access the network.

Validate the manifest structure and task references without running any provider script or check command:

```powershell
.\evals\missions\validate-manifest.ps1
```

Run the deterministic fixture simulator with a fake provider:

```powershell
.\evals\missions\run-fixtures.ps1
```

The runner creates a unique `.tmp-run-<guid>` root beside these fixtures, initializes a disposable Git repository for each scenario and task, applies only the fixture's scripted file writes, checks dependency order and recovery assertions, and removes only that generated root in a `finally` block. `-KeepWorkspaces` retains the generated fixture root for inspection. It never runs a provider or any command text stored in `checks`. Check outcomes in the report are scripted fixture evidence. This tests deterministic scenario setup and expected orchestration outcomes, not PocketPilot's live runtime behavior or real test execution.

The validator checks the version, offline fake-provider metadata, required fields, unique scenario/task IDs, dependency references, provider-script task references, and relative fixture paths. It is read-only.

Do not point these scenarios at a developer checkout. Keep each run's repository, worktrees, and outputs inside its own generated temporary root. For interruption cases, restart only the fixture runtime instance. Do not simulate quota by calling a real provider.

## Evidence to record

For each run, retain the scenario ID and fixture version, runtime build revision, mission/task/attempt IDs, task ordering and status transitions, selected provider, candidate or worktree identity, changed-path list, check commands and exit codes, interruption/recovery events, and any reported usage. Record unknown usage as unknown. Store a diff or digest from the disposable workspace and note whether expected changes and unrelated files were preserved.

For conflict, failing-check, interruption, and provider-exhausted cases, record the blocking reason and confirm no false success or unauthorized follow-up dispatch occurred. These fixtures do not establish comparative quality, speed, or token savings. Benchmark claims require a separate controlled evaluation with repeated matched runs and human-reviewed results.

## Comparative reports and planner rollout

The optional plan preview and apply workflow is disabled by default. Set
`POCKETPILOT_MISSION_PLANNER_ENABLED=1` in the environment of the runtime and
restart it to opt in. The desktop reads the runtime status. Manual mission
creation, task entry and task execution remain available with the flag off.
To roll back, remove the variable or set it to `0`, then restart the runtime.
Existing missions and tasks remain in the database. The flag does not cancel
running work or remove previously applied tasks. Inspect active missions before
restarting, since normal runtime interruption recovery still applies.

`report-comparison.mjs` reads a JSONL file of recorded runs and prints a JSON
report. It never launches providers or executes checks. Each run needs a unique
`runId`, a `variant` of `legacy`, `engine` or `standalone`, and matching
`scenario`, `revision`, `instructions`, `modelSettings` and `budget`
strings. Use identifiers or hashes for long instructions and settings. Record
`checksPassed`, `diffAccepted`, `falseSuccess`, `lostEdits` and
`unauthorizedChanges` as booleans after independent checks and blinded diff
review. Record `durationSeconds` and `humanInterventions` as numbers.
Optionally record `tokens` and a `tokenBasis` describing the same accounting
method across variants, plus `parallelizable`, `interrupted` and
`recoveredSafely` booleans. Leave unavailable token usage null. Each matched
group needs at least two runs per variant and equal sample sizes.

Run `node evals/missions/report-comparison.mjs path/to/recorded-runs.jsonl`.
Run the reporter's synthetic unit tests with
`node --test evals/missions/test-report-comparison.mjs`. Reported targets are
indicative and require human review. Usability and responsiveness need separate
measurements. Do not widen rollout on fixture results or incomplete comparisons.
Live runs require an agreed budget and are not performed by these scripts.

### Opt-in local runtime runs

`PocketPilot eval mission-live` runs the manifest scenarios through the already
running local runtime and a provider explicitly named by the operator. It is a
paid-provider-capable operation and is never used by fixture tests. Example
invocation (review provider terms and remaining quota first):

```powershell
PocketPilot eval mission-live --manifest evals/missions/manifest.json --provider codex --variant engine --run-id trial-01 --output evals/missions/runs/trial-01.jsonl --workspace-root E:\EvalRuns\trial-01 --model-settings codex-default --max-dispatch-turns 12 --max-elapsed-seconds 1800 --max-concurrency 1 --acknowledge-live-provider-costs
```

The command requires explicit provider-cost acknowledgment, a registered
provider, a new empty workspace root under runtime-allowed roots, positive
dispatch and elapsed-time limits, concurrency, a run ID, and a separate output
path. It checks quota before dispatch and refuses a reported exhausted quota.
Unknown quota remains unknown. The runtime budget limits dispatch count and
elapsed mission time. Provider charges can exceed expectations within an
individual active request, so set conservative limits and monitor the provider.
Ctrl+C and the elapsed limit request cancellation of active mission tasks.
Generated workspaces are preserved for review and recovery.

Each JSONL line records the scenario base tree, runtime mission and task
statuses, changed paths, reported usage when available, and an explicit marker
that the harness did not run fixture check commands. Human review fields are
left null. Independent checks and blinded diff acceptance must be recorded
before constructing reporter input. Run each variant on the same manifest,
revision, instructions, model settings and budgets, with at least two repeats.
This harness does not automate the legacy or standalone variants, usability
studies, blinded scoring, or any live run in this repository session.
