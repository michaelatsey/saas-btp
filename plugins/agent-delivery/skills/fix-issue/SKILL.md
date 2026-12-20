---
name: fix-issue
description: Take one GitHub issue from reading to pull request - branch, change, tests, verification, agreement review with a second reviewer, commit, push, pull request. Merging stays human.
disable-model-invocation: true
---

# Fix one issue

Work on GitHub issue $ARGUMENTS, from reading it to opening its pull request.

One issue, one branch, one pull request. Anything you find that the issue does not
list is a separate issue: report it, do not fix it here.

## 1. Read the issue

First check the repository profile, `.claude/agent-profile.json` at the root of the work
tree (ADR-ORG-016). It says which logins to trust, which paths are protected, which decisions
index and issues convention apply, how to verify a change, and the run's bounds:

```bash
${CLAUDE_PLUGIN_ROOT}/skills/fix-issue/profile.sh check
```

Exit `3`: the profile is missing or invalid, and the output names each key at fault; stop
for the maintainer, who fixes the profile in an issue he approves (ADR-ORG-009). Below,
`profile.sh get <key>` reads one value.

```bash
gh issue view $ARGUMENTS
```

Read its Goal, Scope, Out of scope, Done when and Proof. If a point is ambiguous, or
"Done when" cannot be verified as written, ask before changing a file.

Then check the attempts bound (Bounds of a run, below):

```bash
${CLAUDE_PLUGIN_ROOT}/skills/fix-issue/attempts.sh $ARGUMENTS
```

Exit `9`: the issue has reached its attempts; declare the stop with reason `attempts`, the
value and the limit its output line gives, and stop for the maintainer. Exit `2`: the
count could not be made; stop and say so.

## 2. Plan the change, unless it is trivial

First read the plan an earlier attempt left on the issue (issue #398):

```bash
${CLAUDE_PLUGIN_ROOT}/skills/fix-issue/run-plan.sh latest $ARGUMENTS
```

Exit `0`: plan from that comment. Start from its plan, revise it for each blocking finding
its ledger leaves open and for each direction of the maintainer in the issue body, and say
in the conversation which comment it came from and what changed. Exit `1`: there is none.
Exit `2`: the comments could not be read; stop and say so.

If the diff can be described in one sentence, skip this step and say so.

Otherwise - the approach is uncertain, the change spans several files, or the code is
unfamiliar - write a short plan in the conversation, never in a repository file: the
files to touch, the order of work, the tests, and the decisions in the decisions index
(`profile.sh get decisions_index`) that bear on the change.

Then run the agreement review (below) on the plan, against the issue and the decisions
index. The plan reaches the reviewers through a scratch file outside the repository.
Create the branch only when the review's decision is `continue`; otherwise stop for the
maintainer.

Before creating the branch or stopping, whatever the decision, post the plan on the issue,
so that a later attempt starts from it. Write to the scratch directory a file with three
sections, each heading on its own line: `## Plan` (the plan as last given to the
reviewers), `## Obligations` (the
`$R obligations` output, or `none`) and `## Ledger` (the step's ledger, The ledger below).
Then:

```bash
${CLAUDE_PLUGIN_ROOT}/skills/fix-issue/run-plan.sh post $ARGUMENTS <continue|stop> <file>
```

Exit `3` or `9` (`review.sh scan` refused the file): rebuild it without the value, or with
the repository root replaced by `.`, and post once more. Refused again, or exit `2`: say
so in the conversation and in the declared stop if there is one; that alone does not stop
the run. `run-plan.test.sh` tests the script.

Keep the plan's verification obligations (`$R obligations`, Deciding): step 7
checks each of them.

## 3. Create the branch

Start from an up-to-date `main` with a clean working tree. Create the branch before
changing any file, named as the root `CLAUDE.md` prescribes.

## 4. Change only what the issue lists

Check the decisions index (`profile.sh get decisions_index`) for decisions that bear on
the change. Never settle an open decision as a side effect: if the change appears to
require one, stop and say so.

## 5. Cover the change with tests

For a change in behaviour, write the test first and show it failing against the
current code; a test that passes before the change tests something else. For a change
with no behaviour to test (documentation, configuration), name the check that stands
in for a test.

While writing the tests and the change, run only the test projects they touch, when the
application's `CLAUDE.md` gives a command for one project: such a run passes the full
suites waiting for the machine's Docker lock. Step 6 runs the full commands.

## 6. Verify, and show the output

Find the verification rules the change triggers, from the paths it changes:

```bash
git diff --name-only main | ${CLAUDE_PLUGIN_ROOT}/skills/fix-issue/profile.sh verify
```

Each line is one rule. A rule with `instructions` names a file: read it and run the build
and test commands it gives; if the file does not exist, stop and say so. A rule with
`commands` lists the commands to run, in order, from the repository root. A path that no
rule covers is verified by the checks named in the issue's Proof.

Show the output; do not assert that it passed. If anything fails, fix it and run
again before going further. Keep the output in the scratch directory: step 7 sends it
to the reviewers. Once it passes, record what it verified:
`bash ${CLAUDE_PLUGIN_ROOT}/skills/fix-issue/verified-diff.sh record <output>` (it marks every new,
non-ignored file intent-to-add, as step 7 does).

## 7. Review the diff, for correctness and against the issue

Two reviews, in this order. Neither replaces the other: the first looks for bugs in the
diff, the second checks it against the issue.

For correctness: run the built-in `/code-review` with no target, so that it covers the
uncommitted changes, new files included. It runs in the background by default, so its
findings arrive later: wait for its findings before going further, and never commit
before they are in. Fix those that affect correctness; report the others without
fixing them. `/code-review` is not part of the agreement rule. If it led to a change,
run step 6 again.

Against the issue: mark every new file with `git add -N <file>`, so that `git diff main`
contains it. Then run the agreement review (below) on `git diff main` with the latest
output of step 6, the repository root replaced by `.` (One cycle, item 1), focused on
the issue's "Done when": every item addressed, each change in behaviour covered by a
test, nothing changed outside the issue's scope, and each verification obligation of step
2 met.

A review that fails or does not come back is not a clean review: stop and say so. A
`draft` decision goes on to step 8 and opens a draft pull request in step 9.

Then run `bash ${CLAUDE_PLUGIN_ROOT}/skills/fix-issue/verified-diff.sh check <latest output of step 6>`.
If it exits `0`, the work tree has not changed since that output: say so, and go on with
it, without running the suite again (the pull request's CI runs it on every push). Any
other exit: run step 6 again.

## 8. Commit

Show `git diff --stat` and the commit message before committing. One commit, in the
format the root `CLAUDE.md` prescribes. The body explains the decision, not the diff:
what was wrong or missing, why this change rather than the alternative, and any
behaviour that changed as a side effect.

## 9. Push and open the pull request

Before the push, fetch `origin/main`. If the branch does not contain it (`git merge-base
--is-ancestor origin/main HEAD` fails), rebase the branch onto `origin/main`. If the rebase
completes without conflict, run step 6 again (build and tests, output shown) before pushing. If
the rebase stops on a conflict, abort it (`git rebase --abort`), push nothing, and stop for the
maintainer with the conflicting files listed. Declare this stop with reason `main-moved`
(Bounds of a run), its `<what was done>` naming the conflicting files and the commits of `main` the
branch lacks (`git log --oneline HEAD..origin/main`); the next attempt plans again from
the `Run plan:` comment.

Push the branch. Before opening the pull request, list the protected paths the branch
changes (ADR-ORG-009 §4); `protected-paths.test.sh` tests the list:

```bash
${CLAUDE_PLUGIN_ROOT}/skills/fix-issue/protected-paths.sh origin/main
```

When it prints any path, the body's first line, above the template's first heading, is
`Changes protected paths (ADR-ORG-009 §4): <paths>. Opened by #$ARGUMENTS, <how>.`, with
every printed path in backticks, separated by commas, and `<how>` either "created by the
maintainer" or "approved in the maintainer's comment <URL>". When it prints nothing, the
body has no such line. Exit `2`: the list could not be made; declare the stop with reason
`failure` and stop for the maintainer.

Then open the pull request into `main`; when the decision of step 7 was `draft`, open it
as a draft (`gh pr create --draft`), and put, right after the protected-paths line if there
is one, the line `Draft for the maintainer's arbitration (ADR-ORG-010 §5): open P1 findings
below.` followed by one line per open finding: its identifier, title, evidence and the
criterion that resolves it. Never mark it ready for review: that is the maintainer's.
Its title is the commit subject. Its body follows `.github/pull_request_template.md`;
"Verification" states only what was run or observed in this session, and carries the
report of step 10, so that the maintainer reviews without re-running anything; "Review"
keeps its box unticked, since it is the maintainer's to tick once they have read the full
diff; "Closing" ends with `Closes #$ARGUMENTS`.

To change a pull request's title or body afterwards, the draft's arbitration included,
use the REST API, never `gh pr edit`, which an agent's token can be refused (issue #371 of
the tooling's repository):

```bash
gh api -X PATCH "repos/{owner}/{repo}/pulls/<number>" -F body=@<file>
```

with `-f title=<title>` for the title; nothing else of the pull request changes.

In auto mode, commit, push and pull request creation run without a permission prompt;
in manual mode they still prompt (ADR-ORG-004, section 3). A prompt is answered, never
routed around: wait for the answer, never look for another way to run the command.

## 10. Stop

Do not merge. Report, in the pull request body and in the conversation:

- the files changed, and why;
- the tests added, and what each one would have caught;
- the verification output;
- each reviewer's verdict in each cycle of steps 2 and 7, whether a first cycle blocked,
  and the `decide` line of each cycle;
- the verification obligations of step 2, and the evidence step 7 found for each;
- the `Run plan:` comment step 2 started from, if any, and the one it posted;
- every finding of the three reviews (the `reviewer` subagent, `/code-review`, the
  second reviewer) and what was done with each; for each blocking finding, its
  identifier, its origin, its priority, its basis, the author's change and its resolution
  per cycle;
- for each second-reviewer run, the Codex version, the model, the `tokens used` and the
  authentication it used, the copy (`copy:` lines), the permission profile and the
  denied paths (`permissions:` line), and the `workdir:` and `sandbox:` lines Codex
  printed, as `review.sh codex` printed them;
- the `pnpm` and `ajv-cli` versions used;
- the write-guard records (`guard:` lines) of every review;
- anything found and deliberately not fixed;
- the pull request URL (conversation only);
- what the issue's Proof asks for that only the maintainer can observe.

## Bounds of a run

A run is bounded by attempts per issue, by its duration and by the time of each call to
the second reviewer. The values are `run_bounds` in the repository profile
(`.claude/agent-profile.json`), a protected path (ADR-ORG-009): never change it, nor any
hook, to get past a bound. Nothing here reads the status line.

- Attempts: step 1 counts, with `attempts.sh`, the pull requests closed without merge
  that close this issue and the stops declared on it. The maintainer can grant an issue
  more attempts with a comment of his own whose first line is `Run attempts granted: <n>`;
  `attempts.sh` adds it to the limit only when the maintainer's login (`logins.maintainer`
  in the repository profile) wrote it. Never post such a comment, nor ask another session
  to.
- Duration: the plugin's hooks (`${CLAUDE_PLUGIN_ROOT}/hooks/hooks.json`) note when the run started and, once it
  has lasted its minutes, refuse every tool call with a reason that begins "Run bound
  reached: duration". Run only the command that reason gives, which declares the stop,
  then report the same in the conversation and stop. Never look for another way to run a
  refused command.
- Second reviewer: `review.sh codex` stops a call that exceeds its minutes and exits `8`
  (One cycle, step 4).

Every stop before the pull request is opened, whatever its cause, is declared on the
issue, so that it counts as an attempt, unless its reason is `reviewer-unavailable`, or
`main-moved` within its own bound:

```bash
${CLAUDE_PLUGIN_ROOT}/skills/fix-issue/declare-stop.sh <issue> <reason> <value> <limit> "<what was done>"
```

`<reason>` is `attempts`, `duration` or `codex-review` for a bound; `reviewer-unavailable`
for `review.sh` exit `6` or `7` (One cycle, item 4), the only stop that is not counted as
an attempt besides `attempts` itself; `main-moved` for the rebase of step 9 stopped on a
conflict, which counts as an attempt only beyond `main_moved_free_stops_per_issue` in
the repository profile (issue #465); `review` for the review cap, a disagreement or a
reviewer that did not come back; `decision` for an open decision or a question only the
maintainer or the client can answer; `failure` for anything else. `<value>` and `<limit>`
are the bound's, or `-` when no bound is involved. `<what was done>` names the branch, the
commits, the pull request if any, the last step reached, and the `Run plan:` comment step 2
posted, if any. The format of the comment is
fixed in `declare-stop.sh`.
`${CLAUDE_PLUGIN_ROOT}/hooks/run-bounds.test.sh` tests the hook, the count and the stop's arguments.

## Agreement review (steps 2 and 7)

A step that needs approval advances without the maintainer on the decision of the
agreement rule, within two cycles (ADR-ORG-010; ADR-ORG-011 for the diff review's second
cycle; ADR-ORG-012 for the plan review's second cycle and for escalated findings). What makes a finding blocking, its
priority and its disposition are defined there and in `AGENTS.md`; the output contract is
`${CLAUDE_PLUGIN_ROOT}/skills/fix-issue/review-output.schema.json`; `review.sh decide` gives the
decision of each cycle.

The reviewers:

- the plugin's `reviewer` subagent (`agent-delivery:reviewer`, limited to `Read`,
  `Glob` and `Grep`);
- the second reviewer, Codex, run only through `review.sh codex`.

`review.sh` (next to this file) holds the mechanical checks, and `review.test.sh` tests
them; below, `R=${CLAUDE_PLUGIN_ROOT}/skills/fix-issue/review.sh`, run from the repository root.

### Scratch directory

Once per run, use a scratch directory outside the repository: the session's scratchpad
if one is given, otherwise `mktemp -d`. Name it in the conversation. Every input,
output and record of the review lives there; `review.sh` refuses a path inside the
repository.

### One cycle

A cycle is one evaluation by each reviewer. A step has at most two cycles.

1. Build one input file per reviewer: a first line stating the task ("Review the plan
   below against issue #N and the decisions index." in step 2; "Review the diff below
   against issue #N, focused on its Done when: every item addressed, each change in
   behaviour covered by a test, nothing changed outside its scope." in step 7); then
   the issue body
   (`gh issue view N --json body -q .body`); then, when the maintainer has directed a
   change of scope during the run, that direction, verbatim; then the plan (step 2) or
   `git diff main`
   (step 7); then, in step 7, the latest output of step 6, with every occurrence of the
   repository root replaced by `.`, since test and build output carries absolute paths:

   ```bash
   root="$(git rev-parse --show-toplevel)"; out="$(cat <step 6 output>)"
   printf '%s\n' "${out//"$root"/.}"
   ```

   then, in step 7, the verification obligations of step 2, each under its identifier
   (`O1`, `O2` ...: `$R obligations` output), with its criterion: all of them in the first
   cycle; in the second, only those that reviewer did not resolve in the first, as
   `$R pending <dir>/obligations.json <dir>/<step>-c1-<reviewer>.json` lists them (`invalid`
   in place of an output that `check` refused). One it resolved is not asked again, and a
   revision that breaks it is a regression (ADR-ORG-011). Then, from the second cycle on,
   that reviewer's own earlier blocking findings, each under the identifier `$R ids` gives
   it (`C` for the `reviewer` subagent, `X` for the second reviewer), with what the author
   changed for it. Before either reviewer runs, write each reviewer's identifiers file
   with `$R idsfile`, never by hand (issue #445), `C` for the `reviewer` subagent and `X`
   for the second reviewer:

   ```bash
   $R idsfile <dir>/<step>-c<n>-<reviewer>.ids <C|X> \
     [--obligations <dir>/obligations.json] [--previous <dir>/<step>-c1-<reviewer>.json]
   ```

   with `--obligations` in step 7 only, `--previous` in the second cycle only (`invalid` in
   place of an output that `check` refused). It writes the obligations that reviewer has
   not resolved, then its earlier blocking findings, one per line (identifier, priority,
   title), and an empty file when there is none. The input lists exactly the identifiers
   that file holds: that reviewer must answer each of them, and no other, in its
   `resolutions`. Within a cycle, neither input holds the other reviewer's output.

   The plan or the diff given to the reviewers names no finding identifier (`C<n>`, `X<n>`,
   `O<n>`): what the author changed for each finding goes only in that reviewer's own
   section of its input, under its identifier, so that no reviewer is led to answer an
   identifier its input did not list (issue #422). In step 2, before building the inputs of
   a cycle, run `$R noids <plan file>` on the plan as it will be given. Exit `10` names the
   identifiers and their lines: rebuild the plan without them, and run it again. In step 7,
   write none into the diff (a comment, a test name, a message); `noids` is not run on
   `git diff main`, whose code may hold such a word for its own reasons.

   Once an input is complete, and before either reviewer runs, mark it, then change it no
   more (ADR-ORG-013):

   ```bash
   $R mark <dir>/<step>-c<n>-<reviewer>.in
   ```

   It inserts random read markers, each on a line of its own, through the input and at its
   end, and lists them in `<dir>/<step>-c<n>-<reviewer>.in.markers`; `check` requires the
   reviewer's `read_markers` to be every one of them, in order. An input is marked once
   (`2` otherwise): an input to change, as after the scan's exit `9`, is rebuilt from the
   start, its markers file removed, and marked again.
2. The `reviewer` subagent:
   - `$R guard <dir>/<step>-c<n>-claude.before`;
   - delegate to the `agent-delivery:reviewer` subagent with this prompt, whatever the input's size, and
     nothing else: "Review the input in the file `<dir>/<step>-c<n>-claude.in`. Read all of
     it, in order, with as many Read calls as it takes, before you review." Never paste the
     input into the prompt (ADR-ORG-013);
   - write its final message, verbatim, to `<dir>/<step>-c<n>-claude.json`;
   - `$R guard <dir>/<step>-c<n>-claude.after`, then
     `$R compare <dir>/<step>-c<n>-claude.before <dir>/<step>-c<n>-claude.after`;
   - `$R check <dir>/<step>-c<n>-claude.json <dir>/<step>-c<n>-claude.ids --markers
     <dir>/<step>-c<n>-claude.in.markers`.
3. The second reviewer:
   `$R codex <dir>/<step>-c<n>-codex.in <dir>/<step>-c<n>-codex.json <dir>/<step>-c<n>-codex
   <dir>/<step>-c<n>-codex.ids`. It scans the input for secret-shaped values before
   anything reaches Codex; copies every file
   git does not ignore (tracked and untracked) into its own `mktemp -d`, outside the
   repository and the scratch directory, and refuses (`2`) when that copy would hold a
   `.codex/` entry; records the authentication; guards the working tree around the run;
   runs `codex exec --ephemeral --ignore-user-config --skip-git-repo-check -C <copy>`
   with a permission profile passed through `-c` (extends `:read-only`, denies every
   path that reaches the repository root, every other worktree of the repository and
   the common git directory, found from `/proc/self/mountinfo`, selected with
   `default_permissions`) and no `--sandbox`, which would drop the profile;
   `--output-schema <copy>/.fix-issue-review-output.schema.json
   -o <output> - < <input>` (the plugin's schema, copied into the copy); removes the copy; and checks the output against the
   identifiers and the input's read markers. The repository path reaches Codex only through `-c`: never put it in an
   input. The scan also refuses (`9`), before anything reaches Codex, an input holding any
   path the profile denies, and names its lines.
4. Read the exit codes:
   - `3` (a secret-shaped value in the input; it was not sent), `4` (the working tree
     changed during a review), `6` (the second reviewer is unavailable: non-zero exit
     or no output, an exhausted usage limit or a default model the account rejects
     included), `7` (the validator itself could not run: `pnpm` or `ajv-cli` failed,
     which is not the reviewer's output), `8` (the call exceeded its minutes): stop for
     the maintainer. Declare a stop on `6` or `7` with reason `reviewer-unavailable`,
     which is not counted as an attempt (issue #445), and a stop on `8` with reason
     `codex-review`. Never retry with another tool or model, never pass `-m`, and never
     edit the input to get past the secret scan.
   - `9` (the input holds a path of the repository, at the lines `review.sh` names; it
     was not sent): not a stop. Rebuild that input with the repository root replaced by
     `.` (item 1), then run the call again; the cycle is the same cycle. A rebuilt input
     refused with `9` again: stop for the maintainer.
   - `5` from `check` (the output is not JSON, fails the schema, has a verdict that
     disagrees with its blocking findings and resolutions, gives a P0 as an obligation, or
     does not answer exactly the identifiers listed): one blocking finding of that reviewer
     in that cycle. The cycle goes on: give that output to `decide` as `invalid` (Deciding,
     below).
   - Any other exit code, `2` included (a path inside the repository, a usage error, a
     failing command): the review did not run; stop for the maintainer.
   - The subagent returns nothing: the review did not come back; stop and say so.

### The ledger

Keep a ledger in the scratch directory, per step. Each blocking finding has the identifier
`$R ids` gives it from its first-cycle output: `C1`, `C2` ... for the `reviewer` subagent,
`X1`, `X2` ... for the second reviewer; a point both raised keeps both identifiers, is
revised once, and goes back to each reviewer under its own. For each record its origin,
priority, basis, the author's change and its resolution per cycle. Record the obligations
of step 2 under their identifiers (`$R obligations`), every non-blocking finding and what
was done with it, and each cycle's `decide` output.

### Deciding

After each cycle, run, with `invalid` in place of an output that `check` refused:

```bash
$R decide <plan|diff> <cycle> <dir>/<step>-c<n>-claude.json <dir>/<step>-c<n>-codex.json \
  [<dir>/<step>-c<n>-claude.ids <dir>/<step>-c<n>-codex.ids]
```

and apply its first line; the lines after it give the reasons, and `obligations: <n>`
counts the plan's obligations. In the second cycle, give both identifiers files of that
cycle: `decide` reads from them the priority of an identifier a reviewer left unresolved;
without them, any unresolved identifier stops.

- `continue`: the step goes on. In step 2, write the obligations of both cycles' outputs
  that passed `check` with `$R obligations <outputs...> > <dir>/obligations.json`: step 7's
  inputs list them. When `decide` printed `carried:` lines (step 2, second cycle;
  ADR-ORG-012), revise the plan to meet each carried P1's recommendation, record the change
  in the ledger, and write the obligations with
  `$R obligations <outputs...> --carry <dir>/<step>-c2-claude.json <dir>/<step>-c2-codex.json`
  (each that passed `check`): each carried P1 becomes an obligation with `"origin": "plan-c2"`,
  verified in step 7 like the others. This is not a third review of the plan.
- `revise` (first cycle only): revise the plan or the diff for each blocking finding and
  each unresolved obligation, and record the change in the ledger. In step 7, run step 6
  again, so that the second cycle carries the current verification output. Then run the
  second cycle with both reviewers, including one that approved the first; it verifies
  (ADR-ORG-010 §4). An invalid output leaves nothing to revise: record the author's change
  as "none: invalid output", and give that reviewer the `check` error, without identifier,
  in the second cycle's input.
- `draft` (step 7, second cycle only): a P1 is left open, new, earlier or an obligation,
  with no P0, regression or invalid output (ADR-ORG-011). Go on to step 8, and open the
  pull request as a draft listing the open findings (step 9).
- `stop`: stop for the maintainer. An escalated finding stops the plan review and the diff
  review at either cycle, with its reason (ADR-ORG-012).
- A blocking finding the author disputes: a disagreement, stop for the maintainer,
  whatever the decision. The author never dismisses a blocking finding, never changes a
  priority, a disposition or a resolution, and never edits an output.

A blocking finding or an obligation is resolved only when a reviewer's `resolutions`
says so with its evidence: the finding's own reviewer for a finding, both reviewers for
an obligation, each in the first cycle or, if not then, in the second.

To stop for the maintainer: state the reason, the ledger and the scratch directory,
declare the stop on the issue (Bounds of a run), and wait.
