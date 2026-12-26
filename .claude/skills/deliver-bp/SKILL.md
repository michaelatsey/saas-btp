---
name: deliver-bp
description: Deliver one Business Process through its issues - derive the parent issue, its features and their server and client sub-issues from the BP's validated documents (or regroup an existing breakdown by feature), have the breakdown reviewed by both reviewers, create the issues on agreement, then name the next sub-issue to run through /fix-issue, one per run, feature by feature. Never runs /fix-issue, never merges.
disable-model-invocation: true
---

# Deliver one Business Process

Arguments: `$ARGUMENTS`, that is `BP-XXX`, optionally followed by `--dry-run`.

A run does one of three things, decided by what GitHub holds (CLAUDE.md, Working rules: state
lives in GitHub Issues), and printed by `deliver.sh mode`:

- `mode: derive`, the BP has no parent issue yet: derive its breakdown, have it reviewed,
  create the issues, then name the first sub-issue to run;
- `mode: extend`, the BP's parent is open and holds no feature: its breakdown predates features
  (`issues-convention.md` section 4). Derive the missing client sub-issues, group the existing
  sub-issues by feature, have the result reviewed, create it under the parent, then name the
  next sub-issue. A parent created without features is regrouped this way by its next run;
- `mode: next`, the parent holds its features, or is closed: name the next sub-issue to run.

Every run ends by printing one `next:` line, or by stopping for the maintainer, and then stops.
The maintainer runs `/agent-delivery:fix-issue N`, merges, and runs `/deliver-bp BP-XXX` again. This skill
never runs `/fix-issue` (it cannot: `disable-model-invocation: true`), never merges and never
closes an issue.

`D=.claude/skills/deliver-bp/deliver.sh` holds the mechanical checks; `deliver.test.sh`
tests them. Run both from the repository root.

## Scratch directory

Once per run, use a scratch directory outside the repository: the session's scratchpad if
one is given, otherwise `mktemp -d`. Name it in the conversation. The breakdown, the issue
graph, every review input and output, every decision file and the ledger live there, never in
a repository file: the implementation plan is never consigned (`issues-convention.md` section
12). `deliver.sh` and `review.sh` refuse a path inside the repository.

## 1. Locate the BP

`$D title BP-XXX` prints the parent issue's title and fails unless exactly one
`docs/business-processes/BP-XXX-*/` exists. Stop if it fails.

## 2. Read the BP's issues

`$D graph BP-XXX <scratch>/bp-issues.json`. It finds the parent issue by its exact title,
from the issues list rather than the search index, and writes the parent with its body, its
features, and every sub-issue with its feature, body, id and blockers. A direct sub-issue of the
parent holding sub-issues is a feature; it carries `type:story`, and its sub-issues hold none
(exit 2 otherwise).

Then `$D mode <scratch>/bp-issues.json`:

- `mode: derive` (`"parent": null`): go to step 3.
- `mode: extend`: copy `<scratch>/bp-issues.json` to `<scratch>/breakdown/graph.json`, and go to
  step 3.
- `mode: next`: go to step 9.
- Exit 2 from either (two issues with the title, a listing at its limit, a failed read, a
  nesting the convention does not allow): stop.

## 3. Read the BP and what it cites

Read `process.md`, `acceptance.md` and `contract.md`, the `docs/domain/` files they cite,
and every ADR and convention in their `applies` lists: the ADR itself, not its title in the
index. In extend mode, also read every existing sub-issue's body in `graph.json`. This step
runs only when the breakdown is to be derived or extended: a run that only names the next
sub-issue reads GitHub, not the BP.

Stop and report, never choose, on any condition of `issues-convention.md` section 12: an
artifact that is not `validated`; a reference in `applies` that is missing or no longer
active in `decisions-index.md`; the contract contradicting the process, a domain file or an
ADR; a scenario the contract cannot meet. Stop too on a client obligation of the contract
whose surface no active decision names. Changing a BP document is not this skill's work.

## 4. Derive the breakdown

Write, in `<scratch>/breakdown/`, one Markdown body per issue and `manifest.json`:

```json
{
  "bp": "BP-XXX",
  "parent": { "title": "<what step 1 printed>", "labels": ["ctx:...", "type:...", "prio:..."], "body": "parent.md" },
  "features": [
    { "key": "sign-in", "title": "...", "labels": ["ctx:...", "type:story", "prio:..."], "body": "sign-in.md",
      "covers": ["BPXXX-AC-01"], "clients": ["field", "web"], "blocked_by": ["other-feature-key", 296] }
  ],
  "sub_issues": [
    { "key": "kebab-case-key", "title": "...", "labels": ["..."], "body": "kebab-case-key.md",
      "feature": "sign-in", "part": "server", "blocked_by": ["other-key", 184],
      "covers": ["BPXXX-AC-01", "INV-ACCESS-01", "contract.md §5"] }
  ],
  "deferred": [ { "id": "BPXXX-AC-02", "part": "client:web", "reason": "..." } ]
}
```

In extend mode, the parent exists and its existing sub-issues are listed rather than created:

```json
{
  "bp": "BP-XXX",
  "parent": { "number": 255, "body": "parent.md" },
  "features": [ ... ],
  "existing": [ { "number": 270, "feature": "sign-in", "part": "server", "covers": ["..."], "blocked_by": ["new-key"] } ],
  "sub_issues": [ the new sub-issues, the missing client sub-issues among them ],
  "deferred": [ ... ]
}
```

Rules:

- Every issue, the parent and the features included, follows `issues-convention.md`: a plain
  imperative title with no prefix and no trailing period (section 1); exactly one `ctx:*`, one
  `type:*` and one `prio:*` label, plus `offline` when it touches sync (section 2); exactly the
  six `##` headings of section 3, in their order, each non-empty, and no other `##` heading;
  when it carries `offline`, a seventh, `## Offline behavior`, right after `## Proof`, saying
  what happens offline and on reconnect (DoR 6).
- Every body links the BP folder, `docs/business-processes/BP-XXX-<slug>/`, and the
  decisions its work rests on (DoR 4). Paths are repository-relative, never absolute.
- Features (`issues-convention.md` section 4). Every breakdown groups its work by feature: one
  feature per user-visible capability of the BP, `type:story`, its `covers` the scenarios it
  delivers, named in its body; every scenario not deferred in exactly one feature. Its
  `clients` are the applications through which a person reaches its scenarios, the sign-in
  round trip included, each named in its body. A feature that needs another is blocked by it;
  a feature is never blocked by a sub-issue.
- Client parts. Every client obligation the contract states, wherever it states it (BP-002
  `contract.md` §8, BP-001 `contract.md` §6), on the surface the governing decision assigns
  (for BP-002, ADR-ARCH-059 decision 13), is a client sub-issue (`part`: `client:field` or
  `client:web`) of the feature whose capability it serves, or a deferral. The guarantor
  table's `Client (field)`, `Client (web)` and `Client (both)` marks are the lower bound
  `check` enforces; the prose is the rest. Each client of a feature has its client sub-issue.
- A sub-issue is one slice of work for one `/fix-issue` run, merged by one pull request
  (DoR 5). It is a server or client part of one feature (`feature`, `part`), or shared work
  (no `feature`): a schema, a host, a staging deployment, a decision, a change to the
  tooling. Shared work blocks the sub-issues that need it and is never duplicated into
  features. Each staging deployment a feature's proof needs (`issues-convention.md` section 7,
  item 7) is shared work, or an existing issue, blocking the sub-issues that need it. A
  sub-issue's "Done when" states verifiable outcomes, never steps; its "Proof" names the
  tests, by the scenario and invariant identifiers they carry (section 12), and the commands
  of the contract's verification section.
- Dependencies are `blocked_by`: the key of another sub-issue, or the number of an existing
  issue (an open decision, a deployment). A dependency is never written as body text only
  (section 4). A sub-issue a pending decision blocks is blocked by that decision's issue. A
  sub-issue blocked by a sub-issue of another feature requires its own feature to be blocked,
  directly or through other features, by that feature.
- Coverage. Every scenario of `acceptance.md`, every invariant in the `applies` of
  `contract.md`, and every numbered section of `contract.md`, written `contract.md §N`, is
  either covered, that is listed in the `covers` of a sub-issue (new or existing) and named in
  its body, or deferred, that is listed in `deferred` with its reason and stated in the
  parent's "Out of scope". A deferral with a `part` defers that client part only. An
  identifier covered only in part (a client part the contract leaves out of the pilot, a proof
  pending a decision) is covered, and its deferred part is stated in the parent's "Out of
  scope".
- Work that a decision the BP cites prescribes, and that the repository does not hold yet
  (a library to copy, a change a decision requires in it, a test project), is a sub-issue of
  its own, or an existing issue named as a blocker. It is never left implicit in another
  issue's Context. When the decision asks for one pull request per change, each change is
  its own sub-issue. Check what the repository holds before deciding that something exists.
- Each sub-issue's "Proof" carries, for every identifier it covers, the proof level
  `contract.md`'s guarantor table sets for it (Domain, Features, Integration, Host, Client);
  an identifier proven at two levels is covered at each, by one sub-issue or several.
- The parent carries the BP's goal; its "Done when" is that every feature and every shared
  sub-issue is closed and the BP's scenarios in scope are proven. Its Scope lists no task: the
  features and sub-issues are the work. A feature's "Done when" is item 7 of the Definition
  of Done: usable on staging through each client it touches.
- Extend mode. Every sub-issue of `graph.json` is listed in `existing` exactly once: assigned
  to a feature with its `part`, or left as shared work, with the identifiers its body covers.
  The missing client sub-issues are derived as new sub-issues. `blocked_by` on an existing
  entry adds blockers, never removes one. The parent's body is revised (`parent.body`) so that
  its Scope and Out of scope match the extended breakdown. An existing sub-issue's body is
  never edited by this skill: one that an accepted decision changed (for BP-002, the bodies
  ADR-ARCH-059 lists in its Consequences) is updated outside this run.
- Code areas and shared resources. End the Scope of each new sub-issue with its two lines,
  `- Code areas (forecast): ...` and `- Shared resources (forecast): ...`, in the form that the
  plugin's README gives ("The code areas of an issue"): take the paths and the owners that the
  contract names, then look in the repository for the tests, the generated files and the guides
  that change with them, and write `none` when there is none. The resources are those of
  `shared_resources` in `.claude/agent-profile.json`. It is a forecast, not a permission.
- Priorities: `prio:critical` blocks the increment; otherwise the BP's issue priority, lower
  for work no other sub-issue needs.
- A question only the client can answer is never guessed: stop and ask (ADR-ORG-004
  section 4).

## 5. Check the breakdown

`$D check <scratch>/breakdown BP-XXX` checks the mechanical part of the Definition of Ready
and the coverage of step 4: headings, empty sections, labels, the BP link, titles, keys,
`blocked_by` keys and cycles, covered or deferred identifiers, the parent title, and every
label of every issue against the repository's labels, read from GitHub. When the breakdown has
features, is an extension, or the contract marks a client part, it also checks the features:
`type:story`, `covers` and `clients` named in the body, each scenario in exactly one feature, a
sub-issue's scenarios within its feature's, a client sub-issue for each client of a feature and
for each marked client part, a client sub-issue in a feature, a feature blocked by no
sub-issue, and blockers between features. In extend mode it checks `existing` against
`graph.json`: every sub-issue listed once, none from another repository, no feature in the
graph yet, the covers named in each existing body. Exit 8: fix the breakdown and run it again.
Exit 2: the labels could not be read, the list was empty, or `graph.json` is missing in extend
mode; `check` never passes without them; stop. A clean check prints the feature order and the
creation order.

Then run `agent-delivery-areas check <scratch>/breakdown` (the plugin's, on the Bash tool's PATH)
and correct the breakdown until it exits `0`, `$D check` run again after each correction; then
`agent-delivery-areas conflicts <scratch>/breakdown`, which names each pair of sub-issues that
overlaps with neither waiting for the other. An overlap refuses nothing.

The rest of the Definition of Ready is judgment: "Done when" verifiable (DoR 2), the slice
small enough (DoR 5), the offline behavior described (DoR 6), every known dependency linked
(DoR 4). Check each issue against items 1 to 6 yourself, and write the table, one row per
issue and one column per item, to `<scratch>/breakdown/dor.md`.

An issue that fails an item is revised before the run goes further: a slice too large for
one `/fix-issue` run is split, a missing link or dependency is added, an unverifiable "Done
when" is rewritten; then step 5 runs again. When an item cannot be met without a decision
only the maintainer can take, stop for the maintainer. A run, a dry run included, goes past
step 5 only when every issue meets every item of the table.

## 6. Dry run

With `--dry-run`: print the breakdown directory, the outputs of step 5 and the DoR table, and
stop. No review, no GitHub write.

## 7. Have the breakdown reviewed

The review is the agent-delivery plugin's (ADR-ORG-016), installed outside this repository. Its
`review.sh` is on the Bash tool's PATH as `agent-delivery-review`; the plugin's root is
`$(dirname "$(dirname "$(realpath "$(command -v agent-delivery-review)")")")`. If
`agent-delivery-review` is not found, stop: the plugin is not enabled in this session.

Apply the plugin's `skills/fix-issue/agreement-review.md`, under that root, as written, with
`agreement-exits.md` beside it at an exit code other than `0`, reading its `${CLAUDE_PLUGIN_ROOT}` as that root, its `review.sh` as
`agent-delivery-review` and its subagent as `agent-delivery:reviewer`:
scratch directory, cycles, the two reviewers, `review.sh` and its exit codes, the ledger,
deciding, and stopping for the maintainer. Only these points differ:

- The step is named `breakdown` (`breakdown-c1-claude.json`, `breakdown-c1-codex.json`, and
  so on), and `decide` runs as `agent-delivery-review decide breakdown <cycle> ...`. A
  breakdown has no verification obligations and no draft (ADR-ORG-010 §7): every P0 and P1
  blocks, and after the second cycle anything but `continue` stops for the maintainer.
- Each reviewer's input is, in this order: the task line "Review the issue breakdown below
  against BP-XXX's documents, the issues convention and the decisions index: coverage of the
  contract (contract.md), the features and their client parts, granularity, missing
  dependencies, and the Definition of Ready of every issue. Copy the line 'breakdown digest:
  ...' below, exactly, into your summary."; the line `$D digest <scratch>/breakdown` printed
  (`breakdown digest: <d>`); the repository-relative paths of the three BP documents;
  `manifest.json` and every body, verbatim, each under its file name; in extend mode,
  `graph.json` verbatim, the parent's current body among it; the DoR table; the latest output
  of `$D check`, and of `agent-delivery-areas check` and `conflicts`, on which the reviewers look at
  whether an area is as narrow as the contract allows, whether a place or a resource that the work
  needs is missing, and whether an overlap hides a missing dependency; then, from the second cycle
  on, that reviewer's own earlier blocking findings, each under the identifier `review.sh ids`
  gives it, with what the author changed for it; that reviewer answers each identifier in its `resolutions`. In derive mode there is no issue
  body: no issue exists yet.
- The breakdown names no finding identifier either (the plugin's
  `skills/fix-issue/agreement-review.md`, One cycle, item 1). Before building the inputs of each cycle, run
  `agent-delivery-review noids <scratch>/breakdown/manifest.json` followed by
  every body of `<scratch>/breakdown/`. Exit `10` names the identifiers, their lines and their
  files: rewrite those files without them, and go through step 5 again.
- A revised breakdown goes through step 5 again before the second cycle, whose input carries
  the new digest, `check` output and DoR table. Any change to the breakdown changes its digest,
  and an output carrying an earlier digest approves nothing.

A `continue` decision, as that section defines it, lets the run go on to step 8. Anything else
after the second cycle stops it. When the maintainer decides at the review cap (ADR-ORG-010
§5), apply the decision to
the breakdown if it asks for a change, run step 5 again, and write
`<scratch>/breakdown-decision.md` from the maintainer's message: the line `breakdown digest:
<d>` of the breakdown as it now stands; when the decision changed it, the line `reviewed
digest: <r>`, the digest the last cycle's outputs carry; `## Maintainer's message`, followed by
the message verbatim; for each blocking finding of the last cycle's two outputs, a line
`finding: <its title, exactly>` followed by a line `decision: <the maintainer's decision on
it>`; and, for an output that is not a review output (`review.sh check` exit 5), a line
`invalid output: <its file name>` followed by a line `decision: <...>`. It is the maintainer's
decision, never a reviewer's approval, and it never starts a third cycle.

## 8. Create the issues

Before anything is written, run `agent-delivery-withheld check <file>` on
`<scratch>/breakdown/manifest.json` and on every body of `<scratch>/breakdown/`: these texts become
public. Exit `15` refuses a text that holds a weakness this repository keeps out of public texts
(`SECURITY.md`): stop for the maintainer, in the conversation only. Exit `2`: the text could not be
checked; stop.

`$D create <scratch>/breakdown BP-XXX --agreed <claude.json> <codex.json>`, the last cycle's
two outputs; or, on the maintainer's decision, `$D create <scratch>/breakdown BP-XXX --decided
<scratch>/breakdown-decision.md <claude.json> <codex.json>`. Given either, before writing
anything it recomputes the digest and refuses (exit 2): with `--agreed`, an output that does
not carry exactly that digest, does not approve or keeps a blocking finding; with `--decided`,
a decision file without the current digest, the reviewed digest when the breakdown changed
since the outputs, the message, or a decision for each blocking finding and each invalid
output. An extension is never created without one of the two; in derive mode, a call without
them is not refused (the derive path is unchanged), so step 8 always passes them. `create`
then runs `check` again, and refuses (exit 2):
in derive mode, if an issue already has the parent's title; in extend mode, if GitHub no longer
holds what `graph.json` read (the parent's body, a sub-issue's state, body, feature or
blockers); and if a label does not exist, or an external blocker is not an issue of the
repository.

It then writes, recording every number in `<scratch>/breakdown/created.json`, the agreement or
the decision under `agreement`: in derive mode, the parent; in extend mode, the parent's revised
body; then each feature under the parent, with its blockers; in extend mode, each existing
sub-issue assigned to a feature moved under it (the REST call with `replace_parent`); each new
sub-issue in the creation order, under its feature or the parent, blocked by its planned
blockers; in extend mode, the blockers added to existing sub-issues. It reads GitHub back to
verify that the parent holds exactly the planned features, each sub-issue under its planned
feature or the parent, with exactly its planned blockers (ADR-ORG-004 section 3: in auto mode
this runs without a permission prompt).

- Exit 0: report the numbers it printed, then go to step 9 with
  `$D graph BP-XXX <scratch>/bp-issues.json --parent N`, N the parent number in
  `created.json`, never a new lookup by title.
- Exit 9: some issues exist or moved and the breakdown is not as planned. Stop, and report
  what it printed: the maintainer finishes or removes the partial creation before the next run.
- Exit 2: nothing was written; stop for the maintainer.

## 9. Name the next sub-issue

`$D next <scratch>/bp-issues.json` reads the file only. It works one feature at a time
(`issues-convention.md` section 4). The feature in progress is, among the open features whose
blockers are closed and which hold an open sub-issue, one with a closed sub-issue first, then
the first, each by priority (`prio:critical`, `high`, `normal`, `low`), then by the lowest
issue number. Among the open sub-issues with no open blocker, in any repository, it names:

- (a) one of the feature in progress, by priority, then by the lowest issue number;
- (b) otherwise, a shared sub-issue among the open blockers of that feature's open sub-issues,
  directly or through other sub-issues of the graph, by priority, then by number;
- (c) otherwise, the first of all, by priority, then by number.

It never names another feature's sub-issue while (a) or (b) names one. A graph without
features is (c) alone. It prints:

- `next: /agent-delivery:fix-issue N`;
- `next: none, no open sub-issue of #P is unblocked`, followed by each open sub-issue and its
  open blockers;
- `next: none, every sub-issue of #P is closed`: the BP's work is done; closing the features
  and the parent is the maintainer's;
- after any of these, one line per open feature whose sub-issues are all closed: it is closed
  once usable on staging through each client it touches (`issues-convention.md` section 7,
  item 7), by the maintainer.

Exit 8 (`stop:`): no parent, a parent with no sub-issue, or a sub-issue of the set considered
without exactly one priority label. Its labels are never guessed; stop for the maintainer.

Print the lines and stop.

## When a run stops

A run stops for the maintainer on every escalation point of ADR-ORG-004 section 4 and of the
agreement review: a step 3 condition, a question only the client can answer, a disputed or
remaining blocking finding, a reviewer that is unavailable or did not come back, a secret in
an input, a write during a review, a validator failure, a refused agreement, a GitHub state
changed since the graph was read, a partial creation, or a `stop:` line. State the reason, the
ledger if a review ran, and the scratch directory, and wait.

## Report

In the conversation: the step the run ended at; the mode; the issues created and moved, with
their numbers, if any; the agreement or the maintainer's decision `created.json` records; for
each review cycle, each reviewer's verdict and every finding with what was done with it; for
each second-reviewer run, what `review.sh codex` printed (Codex version, model, `tokens used`,
authentication, copy, permissions, `workdir:`, `sandbox:`); the `guard:` lines; and the
`next:` line.
