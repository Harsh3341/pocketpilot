# PocketPilot agent packages and workflows

## Agent package manifest

PocketPilot packages are data-only in this release. They may distribute `SKILL.md` files, but PocketPilot does not execute scripts or load UI code from a package.

An installable folder or HTTPS Git repository contains `pocketpilot.plugin.json` at its root:

```json
{
  "manifestVersion": 1,
  "id": "example.review-skills",
  "name": "Review Skills",
  "version": "1.0.0",
  "description": "Reusable code review instructions",
  "providers": ["claude", "codex"],
  "capabilities": [],
  "skills": ["skills/review/SKILL.md"]
}
```

The `skills` field is discovered from `skills/**/SKILL.md`; each skill should have standard YAML frontmatter with `name` and `description`. `providers` currently accepts `claude` and `codex`. A package installs disabled. Review its manifest and bundled skills in the IDE, then enable it to copy those skills into the matching user skill directories. PocketPilot writes a small ownership marker beside managed skills so disabling or uninstalling a package removes only files PocketPilot installed.

Catalog URLs must use HTTPS and return either an array or an object with a `plugins` array. Each entry has `id`, `name`, `version`, `description`, `source`, and optional `providers` fields. `source` is an HTTPS Git URL or another catalog-supported source that resolves to a package folder. Refreshing a package installs it disabled so its new manifest and skills can be reviewed before enabling.

## Workflows

Workflow definitions and run checkpoints are stored in PocketPilot's local SQLite metadata. A workflow is a versioned, ordered list of `agent` steps and `approval` gates. Agent steps create a PocketPilot session in the selected workspace and wait for the turn to finish. Approval gates pause the run until the user approves it in the Workflows view. Runs resume from their last checkpoint after the runtime restarts. Scheduled and event triggers are not part of this release.
