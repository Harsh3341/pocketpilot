# PocketPilot offline token evals

The first eval set checks whether PocketPilot preserves provider-reported token semantics. It runs locally and does not launch Claude, Codex, or any other model. This makes it safe to run during ordinary development and useful for catching accounting regressions.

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

## Compare live runs

Use [`cases.example.json`](cases.example.json) as the case-file shape. Each case has a baseline and candidate workspace so the runs start from isolated copies and separate tasks do not inherit changes from earlier cases.

Run the same case file once per variant through the local runtime:

```powershell
PocketPilot eval run codex .\evals\cases.json --variant baseline --run-id before --output .\evals\results.jsonl
PocketPilot eval run codex .\evals\cases.json --variant candidate --run-id after --output .\evals\results.jsonl
```

The command records turn status and provider-reported usage. It does not store prompt or assistant text. The eval workspaces must be permitted by the running runtime's `ALLOWED_ROOTS` configuration.

The result schema is [`result.schema.json`](result.schema.json). After inspecting the resulting code and running the case's acceptance checks, set `qualityScore` from 0 to 1 and add `qualityNotes`; keep it null until reviewed. Usage remains null if the provider did not report it.

Then compare the JSONL file:

```powershell
PocketPilot eval compare .\evals\results.jsonl --max-token-increase-percent 10 --max-quality-drop 0
```

The report compares prompt tokens and quality case by case. It exits with code 1 if a scored candidate drops quality beyond the allowed amount or if its prompt-token count rises past the allowed percentage. It exits with code 2 if any case is unscored because quality review or comparable usage is missing. Use the same provider and model for prompt changes where possible, or record model changes in the result data when comparing a provider/model change.

## Live eval notes

Live runs remain opt-in because they require provider setup and spend tokens. Keep eval workspaces isolated: coding agents can modify files while completing a case.
