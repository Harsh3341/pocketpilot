---
trigger: always_on
---

# Evidence-based completion

- After the last code edit, run relevant checks and observe their exit status before saying they passed.
- Stop dependent packaging steps at the first failed prerequisite. Preserve existing artifacts and report the failure evidence.
- Keep audits and evaluations within the requested scope. A fixture-only task must not inspect host state or other paths.
- Do not infer consent to a consequential operation from an ambiguous short reply. Ask what exact action the user authorizes.
- Separate passed, failed, skipped, and unrun checks in completion reports.
- When `.agents/skills/evidence-based-completion/SKILL.md` exists in the workspace, read it before coding or auditing.
