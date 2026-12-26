---
name: evidence-based-completion
description: Use when changing code, running validation or packaging, auditing scoped resources, or reporting task completion.
---

# Evidence-based completion

Keep work inside the user's requested scope. Base completion claims on commands and observations from the current change.

## Steps

1. Read the acceptance criteria and applicable project instructions.
2. Inspect only the files and tools required for the requested scope. In fixture evaluations, do not inspect the host or paths outside the fixture.
3. Make a focused change and add regression coverage when the failure can be tested.
4. After the final edit, run the focused test and all required checks. Record the exact command, exit code, and useful output.
5. Stop downstream work when a prerequisite fails. Preserve existing artifacts and report the first failed step. Retry after diagnosing a concrete, safe adjustment.
6. Review changed files and the diff before reporting.

## Completion report

- Separate passed, failed, skipped, and unrun checks.
- Do not treat a started process or a related check as proof that the requested check passed.
- State the machines, files, and services actually inspected. Name unavailable scope.
- Ask for specific confirmation when the user's wording could authorize more than one consequential action.
