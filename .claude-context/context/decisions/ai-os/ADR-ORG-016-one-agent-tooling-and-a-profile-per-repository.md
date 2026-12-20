# ADR-ORG-016 — One agent tooling, packaged as a plugin, and a profile per repository

Status: accepted
Date: 2026-12-20
Supersedes: nothing. ADR-ORG-009 §4's table keeps its content and now lives in this repository's
profile; ADR-ORG-015 keeps its decisions, its helper now in the plugin.
Refs: issue #460; parent #458; ADR-ORG-004; ADR-ORG-008; ADR-ORG-009; ADR-ORG-010; ADR-ORG-015.

## Context
`/fix-issue`, the agreement review (`review.sh`, the `reviewer` subagent), the run bounds and
run records (`run-bounds.sh`, `run-record.sh`) and the protected paths lived under `.claude/` of
this repository and named its values: the decisions index and the review schema under
`.claude-context/`, the applications under `apps/`, the trusted accounts by
`author_association == "OWNER"` or `gh api user`, a copy of ADR-ORG-009's table. A second
repository, `atseandco/cloud-platform`, needs the same tooling with other values: OpenTofu checks,
every path protected, the App's and the maintainer's logins (ADR-ORG-015). In a repository of an
organization, the maintainer's comments carry no `OWNER` association, and an installation token
cannot call `gh api user`.

What Claude Code documents [S1] [S2] [S3]:
- A plugin packages skills, agents and hooks; a repository enables it for its contributors with
  `extraKnownMarketplaces` and `enabledPlugins` in `.claude/settings.json`.
- A plugin's skill runs as `/<plugin>:<skill>`, its agent is `<plugin>:<agent>`.
- `${CLAUDE_PLUGIN_ROOT}` is substituted in hook commands and anywhere in skill and agent content;
  it is not in the environment of the Bash tool's commands.
- A marketplace lists plugins in `.claude-plugin/marketplace.json`; a relative source names a
  directory of the marketplace's repository; a `github` marketplace source follows the
  repository's default branch unless pinned.

## Decision

### 1. One tooling, in a plugin
The tooling is the plugin `agent-delivery`, in `plugins/agent-delivery/` of this public
repository, listed by the marketplace `atseandco-agents` (`.claude-plugin/marketplace.json`):
`skills/fix-issue/` (the skill, its scripts, the review output schema), `agents/reviewer.md`,
`hooks/` (`hooks.json`, `run-bounds.sh`, `run-record.sh`) and `identity/` (ADR-ORG-015). Each
repository that uses it enables it from its `.claude/settings.json`, the marketplace read from
GitHub's `main`. No repository keeps a copy: this repository's `.claude/skills/fix-issue/`,
`.claude/hooks/`, `.claude/agents/reviewer.md` and `.claude/identity/` are removed.
`/fix-issue` becomes `/agent-delivery:fix-issue`, and the reviewer `agent-delivery:reviewer`.

### 2. A profile per repository
What the tooling needs to know about a repository is in that repository's
`.claude/agent-profile.json`, format `agent-profile/1`, checked by `profile.sh check` before step 1
of `/agent-delivery:fix-issue` (a run stops on a missing, unknown or invalid key, named): the
repository; the agent's and the maintainer's logins; the decisions index; the issues convention,
its classification (`labels` or `native-types`) and the labels agents may set; the protected-path
table, by class; the verification rules, from changed paths to an instructions file or to
commands; the run bounds, which `.claude/run-bounds.json` held. The profile is a protected path of
class 6 (ADR-ORG-009).

### 3. Trust by login
Grants of attempts and run plans are trusted when posted by the profile's maintainer login, a
plan also by its agent login; an association is not read.

### 4. The repository is the work tree, not the plugin's location
The scripts find the repository from the hook's project or the current work tree, never from
their own path, since a plugin may be installed outside the repository. The review output schema
ships with the plugin and is copied into the reviewer's copy of the repository.

### 5. What stays in a repository
`/deliver-bp` and its Business Process layout stay in this repository (`.claude/skills/`); it
calls the plugin's `review.sh` by its path in this repository. `AGENTS.md`, the profile and
`.claude/settings.json` are each repository's. The status line, a setting and not a plugin
component, points at the plugin's `run-record.sh` by its path in this repository; a repository
without that path records no cost, recorded as not read, never as zero.

### 6. A new repository
A repository adopts the tooling with one pull request: its profile, its `settings.json` enabling
the plugin, and its `AGENTS.md`. Every path of `atseandco/cloud-platform` is protected (class 9),
and its verification runs `tofu fmt -check -recursive`, `tofu init -backend=false` and
`tofu validate`.

## Consequences
- A change to the tooling reaches every repository at its next session after it is merged into
  this repository's `main`; it is reviewed and merged here only.
- `tooling.test.sh` fails when a tooling file names a repository, an owner, a login, an
  application path, `.claude-context` or a label.
- Agent sessions launched before the merge run the old copy; they are relaunched after it, and
  the launch message names `/agent-delivery:fix-issue`.
- The plugin's helper and `gh` shim (ADR-ORG-015) are called by a path in a checkout of this
  repository, since the plugin's installed path changes with each version.

## Alternatives considered
- A copy of the tooling per repository: two copies drift, and a fix must be made twice.
- A git submodule: the same pinning as a plugin without Claude Code loading it; the hooks and the
  subagent would still be wired by hand.
- Values in environment variables: not versioned with the repository, and not checked before a
  run.

## Sources
Read on 2026-12-20.

- [S1] https://code.claude.com/docs/en/plugins/components.md
- [S2] https://code.claude.com/docs/en/plugins/manifest-reference.md
- [S3] https://code.claude.com/docs/en/plugins/marketplace-reference.md
