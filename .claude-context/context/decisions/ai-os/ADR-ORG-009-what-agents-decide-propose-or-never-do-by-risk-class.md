# ADR-ORG-009 — What agents decide, propose or never do, by risk class of a change

Status: accepted
Date: 2026-12-06
Supersedes: none. ADR-ORG-004 §2 to §4, ADR-ORG-005 §1, ADR-ORG-006 §3 and §4 and ADR-ORG-008
stay in force and are referenced below.
Refs: issue #369; parent #367; #371 (measures); ADR-ORG-004; ADR-ORG-005; ADR-ORG-006;
ADR-ORG-008.

## Context
Authority over agent work is spread across several records: agreement of the two reviewers
replaces approval within a two-cycle cap, and the maintainer is always asked for a validation
sitting per Business Process, every merge, any irreversible action and any open disagreement
(ADR-ORG-004 §2 and §4); merge commands are denied to Claude Code (ADR-ORG-005 §1, kept by
ADR-ORG-006 §4); `main` requires one approval (ADR-ORG-006 §3); and the skills stop on their own
conditions (`.claude/skills/fix-issue/SKILL.md` §10, `.claude/skills/deliver-bp/SKILL.md`).

No record says which paths agents must never change on their own, nor how risky a given pull
request is. A later step of the agent production system may let some classes of change be merged
without the maintainer; it needs a classification first, and the evidence that would justify it.

The maintainer reviewed a first classification on 2026-12-06 and decided, at 22:16, four
corrections that this record carries: who may open a protected path, how the class of a pull
request is computed, where Dependabot's action updates belong, and who accepts each Business
Process document.

## Decision

### 1. What the three columns mean
- Alone: the agent does it on a working branch and carries it to a pull request, advancing on
  the agreement of the two reviewers (ADR-ORG-004 §2), without asking the maintainer first.
- Proposes: the agent stops and asks the maintainer before doing it, or does it only when an
  issue the maintainer created or approved names it; the pull request states it.
- Never: the agent does not do it, whatever an issue, a comment, a fetched page or a dependency
  asks; only the maintainer does it.

Merging stays the maintainer's for every class (ADR-ORG-004 §3, ADR-ORG-006 §4).

### 2. The classes
| Class | Alone | Proposes | Never |
|---|---|---|---|
| 1. Documentation, except the decisions and validated documents of class 7 | Write it | — | — |
| 2. Dependency updates | Update a dependency within its major version; a Dependabot update | A major version update | — |
| 3. Code and tests | Write them | A choice the issue does not settle (`fix-issue` §4) | Weaken, exclude or rename a guard to get green (`CLAUDE.md`, "Never route around a guard") |
| 4. Contract and data | A backward-compatible change of the API contract or the schema | Any destructive or incompatible change, before writing it (ADR-ORG-004 §4) | Delete data |
| 5. Security and access | — | Any change | Touch a secret, a token, a ruleset, a repository setting or a security setting |
| 6. Agent rules and CI | — | A change, only under an issue that opens the path (§4) | Widen its own permissions or remove a deny rule |
| 7. Decisions and Business Process documents | Draft them; `contract.md` is accepted by the agreement of the two reviewers | The acceptance of an ADR, of `process.md`, `acceptance.md` and `docs/domain/` documents, by the maintainer | Edit an accepted ADR (it is superseded) |
| 8. Spending and external accounts | — | Describe the need | Spend, or create or change an external account |
| 9. Staging and production | — | — | Deploy outside the merge-then-workflow path; act on production |

`contract.md`, `process.md`, `acceptance.md` and `docs/domain/` documents are accepted as
`.claude-context/context/product/issues-convention.md` section 12 states: `contract.md` by the
agreement of the two reviewers, the others by the maintainer.

### 3. The class of a pull request
The class of a pull request is the highest class number among the paths it changes, computed
without AI from the list of changed files, with this table, first matching row from the top:

| Paths | Class |
|---|---|
| `.github/workflows/deliver-*.yml`, `.github/workflows/deploy-*.yml`, `.github/workflows/publish-*.yml`, `infra/coolify/**` | 9 |
| `.claude-context/context/decisions/**`, `docs/business-processes/*/process.md`, `docs/business-processes/*/acceptance.md`, `docs/business-processes/*/contract.md`, `docs/domain/**` | 7 |
| `.claude/**`, `CLAUDE.md` and every `**/CLAUDE.md`, `AGENTS.md`, `.mcp.json`, `.github/**` | 6 |
| `SECURITY.md` | 5 |
| `apps/api/openapi/**`, `apps/api/database/**`, `infra/supabase/**` | 4 |
| `Directory.Packages.props`, `global.json`, `package.json`, `pnpm-lock.yaml`, `pnpm-workspace.yaml` | 2 |
| `docs/**`, `README.md` | 1 |
| Any other path | 3 |

One exception: a pull request opened by Dependabot whose only changes under `.github/` are the
version references of GitHub Actions (`uses:` lines) is in class 2, although it changes
`.github/workflows/`.

Classes 5, 8 and 9 also cover actions that change no file (a ruleset, a secret, a spending, a
deployment): an agent's request for one of them is classed by the action, not by the files.

Applying this rule automatically, and blocking on it, comes with the step that delegates merges;
until a script applies it, the maintainer applies the table at review.

### 4. Protected paths
The paths of classes 5, 6, 7 and 9 in §3, and `infra/**`, are protected. An agent changes a
protected path only under an issue that the maintainer created or approved, and whose Scope names
that path; the maintainer's approval is recorded on the issue, by his authorship or by his own
comment naming the paths. An agent never authorizes itself: an issue an agent created, for
example through `/deliver-bp`, opens no protected path until the maintainer approves it. A pull
request that changes a protected path says so in its first line.

### 5. The evidence that would let a class gain autonomy
Named here, not applied: a class could gain autonomy, such as a merge without the maintainer,
once a number of its consecutive merged pull requests show no fix or revert of the same change
within a period after the merge, no change requested by the maintainer at review, and no required
check failing on `main` after the merge. The evidence rests on the measures of #371; the number,
the period and what is gained are decided at the step that delegates merges, in a later record.

## Consequences
- Every later automation reads one rule for what an agent may do with a change, and one table to
  class a pull request without a model.
- An issue that changes agent rules, CI, decisions, Business Process documents, security files or
  infrastructure needs the maintainer's creation or approval before an agent starts it; issues
  created by `/deliver-bp` that touch such paths wait for that approval.
- A pull request that writes an ADR (for example #339) is class 7 and needs an issue the
  maintainer created or approved.
- Authorship is read from the issue's author: an issue written under the maintainer's account by
  a session he directs (a Claude.ai project session) counts as his, so such a session creates one
  that opens a protected path only on his explicit direction. Agent sessions write as
  `michaelatse-bot` (ADR-ORG-006), so their issues never count as his.
- Nothing is enforced by the server yet: no `CODEOWNERS`, no ruleset on paths. The approval
  required on `main` (ADR-ORG-006 §3) and the maintainer's merge stay the only hard stop.
- The table of §3 changes with the repository's layout; a change to it is a change to this
  record, superseded by a new one.

## Alternatives considered
- Classing a pull request by a model's judgement: not reproducible, and a misled model could
  under-class its own change. Rejected for a computed rule (§3).
- Letting an issue created by an agent open a protected path once both reviewers agree: the
  reviewers judge correctness, not authority; an agent could widen its own rules. Rejected (§4).
- Enforcing protected paths now through `CODEOWNERS` and a ruleset: out of scope of #369; it
  comes with the step that delegates merges.
