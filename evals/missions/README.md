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

The validator checks the version, offline fake-provider metadata, required fields, unique scenario/task IDs, dependency references, provider-script task references, and relative fixture paths. It is read-only.

Do not point these scenarios at a developer checkout. Keep each run's database, worktrees, and outputs inside its own temporary root. For interruption cases, restart only the fixture runtime instance. Do not simulate quota by calling a real provider.

## Evidence to record

For each run, retain the scenario ID and fixture version, runtime build revision, mission/task/attempt IDs, task ordering and status transitions, selected provider, candidate or worktree identity, changed-path list, check commands and exit codes, interruption/recovery events, and any reported usage. Record unknown usage as unknown. Store a diff or digest from the disposable workspace and note whether expected changes and unrelated files were preserved.

For conflict, failing-check, interruption, and provider-exhausted cases, record the blocking reason and confirm no false success or unauthorized follow-up dispatch occurred. These fixtures do not establish comparative quality, speed, or token savings. Benchmark claims require a separate controlled evaluation with repeated matched runs and human-reviewed results.
