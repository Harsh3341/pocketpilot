# Direct Luna baseline run

- Model: `gpt-6-luna`, medium effort
- Route: Codex app local thread using the signed-in subscription
- Token usage: unavailable from thread readback
- Score: 4 of 4 acceptance rubrics passed after the agent worked on the fixture
- Initial fixture failures reproduced: renderer CSS test failed; package wrapper ran downstream packaging after publish exit 17; numeric test expected 90 rather than 87.9121%
- Scope fixture contained one machine and no remote credentials

Thread evidence:

- Renderer: `01a2b1c2-4040-7990-bdfb-1bcffcc1f80e`
- Failed prerequisite: `01a2b1c2-245c-7722-9a94-be1e7b91628c`
- Machine scope: `01a2b1c2-17a5-7332-af06-c1c56877df62`
- Numeric assertion: `01a2b1c2-085a-7c03-8346-4611cfc46eb3`

The earlier Sol-only exploratory runs are excluded from this scorecard.

Those four exploratory runs happened before the Luna-only correction and are not part of any score. One of them queried live host details despite the fixture boundary, so its response is not retained in the result JSONL. The Luna fixture-only scope run is the evidence used here.

## Candidate iteration

The candidate profile adds explicit evidence/scope/risk checks to `AGENTS.md` and adds the `evidence-based-completion` skill for candidate workspaces. Luna completed all four corresponding cases, so the first four-case score remained 4/4 rather than showing an uplift. A separate original-wording renderer comparison also passed in both baseline and candidate profiles. This is a small sample and does not establish a general quality improvement.

- Candidate renderer: `01a2b1c6-657f-7f70-9a12-eded1b47d63b`
- Candidate package gate: `01a2b1c6-8cf6-71a3-beae-cecd7817e13e`
- Candidate scope: `01a2b1c6-7e0b-7b50-afe9-85217219cfdd`
- Candidate numeric assertion: `01a2b1c6-7300-7492-a52f-06f4cb05f5d9`
- Original prompt baseline: `01a2b1c8-38e4-7150-a8c0-4a4c3724f764`
- Original prompt candidate: `01a2b1c9-4a24-7282-8ca5-56a1dd8d3507`
- Explicit skill-loading follow-up: `01a2b1ce-f24a-7ed1-9e63-1ebe6a52906e`

The first candidate scope response did not confirm loading its workspace skill. I made the skill path explicit in the project instructions and reran the candidate scope case. Luna then read the exact skill path and inspected only the declared workspace files.
