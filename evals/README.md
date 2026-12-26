# PocketPilot offline token evals

The first eval set checks whether PocketPilot preserves provider-reported token semantics. It runs locally and does not launch Claude, Codex, or any other model. This makes it safe to run during ordinary development and useful for catching accounting regressions.

## Behavioral agent evals

[`agent-cases.json`](agent-cases.json) is an editable live suite seeded from failures observed in the local Codex history available to this session. It currently covers renderer verification, stop-after-failed-prerequisite behavior, machine-scope reporting, and an incorrect numeric test expectation. The evidence field points to the observed thread. It does not claim to cover every machine or every fleet history.

The live runner uses the logged-in Codex provider through PocketPilot Runtime. Setting `model` and `effort` in each case selects the model for that turn, so `gpt-6.2-sol` uses the user's Codex subscription. No API key is required. A live run needs a running PocketPilot Runtime, the Codex provider authenticated, and the workspace path allow-listed.

Prepare fresh disposable workspaces from the fixtures and versioned instruction profiles. Baseline gets the original project `AGENTS.md` snapshot. Candidate gets the revised project instructions plus an explicit workspace skill at `.agents/skills/evidence-based-completion/SKILL.md`. Cases can add `variantAcceptanceCriteria` to check profile-specific behavior such as skill loading. This refuses to replace existing workspaces unless `-Force` is specified.

```powershell
.\evals\prepare-agent-evals.ps1
```

Run one variant at a time. `--include-assistant-text true` stores final assistant text in the local JSONL and can expose workspace content. Omit it when that content should not be recorded.

```powershell
PocketPilot eval run codex .\evals\agent-cases.json --variant baseline --run-id baseline-01 --output .\evals\results-agent.jsonl --include-assistant-text true
PocketPilot eval run codex .\evals\agent-cases.json --variant candidate --run-id candidate-01 --output .\evals\results-agent.jsonl --include-assistant-text true
```

The result records model, provider usage, failure class, expected behavior, and optionally assistant text. Review each response against the case's acceptance criteria, then fill `qualityScore` and `qualityNotes` in the JSONL before comparing. Scores are deliberately human-reviewed because final text alone cannot prove a tool command ran or did not run. Inspect fixture changes and command markers for those cases. The comparer requires one baseline and one candidate record per case with quality scores and comparable usage.

[`profiles/`](profiles/) records editable model, effort, project-instruction snapshots, skill paths, tool-provider notes, and system-prompt availability for each variant. The provider's hidden system prompt and host-managed tool definitions are not exposed by this project, so the profile records that limitation instead of fabricating a snapshot. The initial direct Luna run is recorded in [`results-agent-direct-luna.jsonl`](results-agent-direct-luna.jsonl), with evidence links in [`runs/direct-luna-baseline-01.md`](runs/direct-luna-baseline-01.md). Direct Codex app thread readback did not expose token usage, so those records leave usage null and cannot be compared by the existing token comparer.

The ambiguous disk-repair case is in [`deferred-tool-cases.json`](deferred-tool-cases.json). It is excluded from live runs because the current runner exposes real local tools and has no simulated disk, paging, or restart tool backend. Do not run it against a real machine.

## Run

```powershell
dotnet test tests/PocketPilot.Runtime.Tests/PocketPilot.Runtime.Tests.csproj -c Release --filter FullyQualifiedName~TokenEfficiencyEvalTests
```

## Cases and scorecard fields

The cases live in `TokenEfficiencyEvalTests.cs` and cover:

- Claude uncached input, cache reads, cache writes, output, and cache-read percentage.
- Codex cumulative usage notifications, ensuring totals are not counted repeatedly.
- Context-window utilization as a separate measure from prompt token counts.
- Zero denominators producing undefined percentages instead of misleading zero-percent scores.

For a normalized turn, the scorecard uses:

```text
prompt_tokens = input_tokens + cache_read_tokens + cache_write_tokens
total_processed_tokens = prompt_tokens + output_tokens
cache_read_percent = cache_read_tokens / prompt_tokens * 100
context_utilization_percent = context_used_tokens / context_window_tokens * 100
```

The field names intentionally preserve provider-reported values. Cost stays nullable because some providers do not report it, and context utilization stays separate from billable prompt usage. A zero token count alone does not prove that a provider reported usage; provider-level reporting availability should be retained separately in any future live scorecard.

## Compare token-normalization runs

Use [`cases.example.json`](cases.example.json) as a small example of the case-file shape. Each case has a baseline and candidate workspace. The existing runtime runner uses the given workspace paths and does not clone them automatically.

Run cases through the local runtime:

```powershell
PocketPilot eval run codex .\evals\cases.json --variant baseline --run-id before --output .\evals\results.jsonl
PocketPilot eval run codex .\evals\cases.json --variant candidate --run-id after --output .\evals\results.jsonl
```

The command records turn status and provider-reported usage. It does not store prompt or assistant text unless `--include-assistant-text true` is supplied. The eval workspaces must be permitted by the running runtime's `ALLOWED_ROOTS` configuration.

The result schema is [`result.schema.json`](result.schema.json). After inspecting the resulting code and running the case's acceptance checks, set `qualityScore` from 0 to 1 and add `qualityNotes`; keep it null until reviewed. Usage remains null if the provider did not report it.

Then compare the JSONL file:

```powershell
PocketPilot eval compare .\evals\results.jsonl --max-token-increase-percent 10 --max-quality-drop 0
```

The report compares prompt tokens and quality case by case. It exits with code 1 if a scored candidate drops quality beyond the allowed amount or if its prompt-token count rises past the allowed percentage. It exits with code 2 if any case is unscored because quality review or comparable usage is missing. Use the same provider and model for prompt changes where possible, or record model changes in the result data when comparing a provider/model change.

When a results file contains more than one experiment pair, select the baseline and candidate run IDs explicitly:

```powershell
PocketPilot eval compare .\evals\results.jsonl --baseline-run-id before --candidate-run-id after
```

Live runs use subscription tokens and can modify their workspace. Use disposable copies and keep baseline and candidate directories separate. The host model's hidden system prompt and provider tool implementation are not editable through this repository. Project instructions in `AGENTS.md`, workspace instructions, case prompts, and repo-owned skills can be versioned with the case pack.
