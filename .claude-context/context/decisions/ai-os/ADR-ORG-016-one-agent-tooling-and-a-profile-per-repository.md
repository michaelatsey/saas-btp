# ADR-ORG-016 — One agent tooling, in its own repository, and a profile per repository

Status: accepted
Date: 2026-12-21
Supersedes: nothing. ADR-ORG-009 §4's table keeps its content and now lives in this repository's
profile; ADR-ORG-015 keeps its decisions, its helper now in the tooling's repository.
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

What Claude Code documents [S1] [S2] [S3] [S4]:
- A plugin packages skills, agents, hooks and executables; a repository enables it for its
  contributors with `extraKnownMarketplaces` and `enabledPlugins` in `.claude/settings.json`.
- A plugin's skill runs as `/<plugin>:<skill>`, its agent is `<plugin>:<agent>`.
- `${CLAUDE_PLUGIN_ROOT}` is substituted in hook commands and anywhere in skill and agent content;
  it is not in the environment of the Bash tool's commands. The files of the plugin's `bin/` are on
  the Bash tool's `PATH` while the plugin is enabled, after the user's own entries.
- A `github` marketplace source follows the repository's default branch unless `ref` names a
  branch, a tag or a full commit SHA; a SHA requires Claude Code 2.1.324 or later.
- An installed plugin is copied to `cache/<marketplace>/<plugin>/<version>/` under the plugins
  root (`~/.claude/plugins`, or `CLAUDE_CODE_PLUGIN_CACHE_DIR`); the manifest's `version` comes
  first. `known_marketplaces.json` is one per user; `installed_plugins.json` records each
  install with its scope.
- A status line is a setting, not a plugin component.

Observed on the maintainer's workstation, Claude Code 2.1.353 (proof on #460, issuecomment-7895616278):
two clones with project-scope installs of 1.0.0 and 1.1.0 each load their own copy; the user's
single marketplace record follows the last clone where the marketplace was added.

## Decision

### 1. One tooling, in its own repository
The tooling is the plugin `agent-delivery`, in the public repository `atseandco/agent-delivery`,
listed by its marketplace `atseandco-agents`: the skill `fix-issue` (its scripts, the review
output schema), the agent `reviewer`, the hooks (`run-bounds.sh`, `run-record.sh`), the identity
helper (ADR-ORG-015), and `bin/` (`agent-delivery-review`, `agent-delivery-profile`). It is
changed only there, by pull request, its agents acting as the App `tooling-agents`, installed on
that repository alone, and tested there by its own CI, the review output schema's strict-mode
check included. No product keeps a copy: this repository keeps no `plugins/` and no
`.claude-plugin/`. `/fix-issue` is `/agent-delivery:fix-issue`, the reviewer
`agent-delivery:reviewer`.

### 2. Each product pins one commit
Each product enables the plugin from its `.claude/settings.json`, the marketplace source
`{"source": "github", "repo": "atseandco/agent-delivery", "ref": "<full commit SHA>"}`. A
version of the tooling reaches a product only by a pull request of that product that changes the
SHA. The plugin's manifest carries a `version`, raised on every change, so that each pinned commit
has its own cache directory. On a workstation that holds clones of several products:
- each clone installs the plugin with `--scope project`;
- to take up a pin, in that clone: `claude plugin marketplace add "atseandco/agent-delivery#<SHA>"
  --scope project`, then `claude plugin update agent-delivery@atseandco-agents --scope project`
  (or `install` the first time); never `update` alone, since the user's marketplace record may
  point at another product's commit;
- a session loads the copy its clone installed, whatever the marketplace record says.

### 3. A profile per repository
What the tooling needs to know about a repository is in that repository's
`.claude/agent-profile.json`, format `agent-profile/1`, checked by `profile.sh check` before step 1
of `/agent-delivery:fix-issue` (a run stops on a missing, unknown or invalid key, named): the
repository; the agent's and the maintainer's logins; the decisions index; the issues convention,
its classification (`labels` or `native-types`) and the labels agents may set; the protected-path
table, by class; the verification rules, from changed paths to an instructions file or to
commands; the run bounds. The profile is a protected path of class 6 (ADR-ORG-009). It is added by
the same pull request that enables the plugin: the run-bounds hook refuses every tool call of a
session whose repository enables the plugin without a profile, and its duration bound applies to
every session of the repository, not only to `/agent-delivery:fix-issue`.

### 4. Trust by login
Grants of attempts and run plans are trusted when posted by the profile's maintainer login, a
plan also by its agent login; an association is not read.

### 5. The repository is the work tree, not the plugin's location
The scripts find the repository from the hook's project or the current work tree, never from
their own path. The review output schema ships with the plugin; `review.sh` copies it into the
copy of the repository the second reviewer reads.

### 6. What stays in a product
`/deliver-bp`, its Business Process layout and `scripts/metrics/feature-report.sh` stay in this
repository, with their tests. `/deliver-bp` calls the review as `agent-delivery-review` and reads
the plugin's `skills/fix-issue/SKILL.md` under the root that command resolves to. `AGENTS.md`,
the profile and `.claude/settings.json` are each repository's. The status line runs
`run-record.sh statusline` from the installed copy of the pinned version
(`cache/atseandco-agents/agent-delivery/<version>/hooks/run-record.sh`); without it a run record
carries no cost, recorded as not read, never as zero. `scripts/ci/check-agent-tooling.sh`,
on every pull request, fetches the pinned commit and checks the pin, the enabled plugin, that the
status line names that commit's version, the profile, and that no copy of the tooling is kept.

### 7. Identities and the workstation
A workspace acts on GitHub as one identity: the App of its repository (ADR-ORG-015), or this
repository's agent account until it moves into the organization (issue #500). No dedicated Linux
user separates the workspaces: the key of each App is bounded on GitHub's side, by its
permissions and its installation. Sessions are launched by `claude-agent <workspace>`, which sets
the identity of the workspace; the launcher is versioned in `atseandco/agent-delivery`, with the
identity helper it calls.

### 8. A new repository
A repository adopts the tooling with one pull request: its profile, its `settings.json` pinning
and enabling the plugin, its status line, and its `AGENTS.md`. Every path of
`atseandco/cloud-platform` is protected (class 9), and its verification runs
`tofu fmt -check -recursive`, `tofu init -backend=false` and `tofu validate`.

## Consequences
- A change to the tooling is reviewed and merged in `atseandco/agent-delivery`, then reaches each
  product by that product's pull request moving its pin, at its own pace.
- Moving a pin changes `.claude/settings.json`, a protected path of class 6: the pull request
  needs the maintainer's approval (ADR-ORG-009 §4), and its status line names the new version.
- Each clone runs the two commands of §2 after the pin moves; agent sessions launched before
  run the old copy and are relaunched after it.
- Until the launcher is versioned in `atseandco/agent-delivery`, it lives in the maintainer's shell
  configuration and calls the identity helper from a frozen checkout of this repository; both go
  once the versioned launcher replaces them.
- `atseandco/agent-delivery`'s `tooling.test.sh` fails when a tooling file names a product
  repository, an owner, a login, an application path, `.claude-context` or a label.

## Alternatives considered
- The plugin inside this repository, the marketplace read from `main`: every product follows
  every change at once, and the tooling's changes go through a product's review and CI.
- A copy of the tooling per repository: two copies drift, and a fix must be made twice.
- A git submodule: the same pinning as a plugin without Claude Code loading it; the hooks and the
  subagent would still be wired by hand.
- A dedicated Linux user per workspace: under WSL a session can still reach root, so it would not
  isolate; the bound is on GitHub's side.
- Values in environment variables: not versioned with the repository, and not checked before a
  run.

## Sources
Read on 2026-12-20.

- [S1] https://code.claude.com/docs/en/plugins/components.md
- [S2] https://code.claude.com/docs/en/plugins/manifest-reference.md
- [S3] https://code.claude.com/docs/en/plugins/marketplace-reference.md
- [S4] https://code.claude.com/docs/en/plugins/loading.md
