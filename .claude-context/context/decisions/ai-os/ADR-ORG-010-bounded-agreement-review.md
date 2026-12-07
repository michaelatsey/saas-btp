# ADR-ORG-010 — Bounded agreement review: blocking by priority, a second cycle that verifies

Status: accepted
Date: 2026-12-07
Supersedes: ADR-ORG-004 §2. ADR-ORG-004 §1 and §3 to §5 stay in force.
Refs: issue #396; parent #367; #371 (measures); ADR-ORG-004; ADR-ORG-009.

## Context
ADR-ORG-004 §2 lets a step advance without the maintainer when both reviewers keep no
blocking finding within two cycles, and calls a finding blocking if it "affects correctness, a
stated requirement or a recorded decision". It sets no severity and no materiality, and
`/fix-issue` treats a revised plan or diff as a new artifact, so that the second cycle is a
second full review.

On 2026-12-07 nine runs stopped on the review (#270, #313, #340, #363); eight of them at the plan
review. The reviewer subagent approved the second cycle in seven. In at least six, the second
reviewer had resolved its first-cycle findings and raised new ones in the second cycle: a day
boundary at midnight UTC, port 65536 in a URL pattern, a CI paths filter on a diff over 3,000
files, which header block of curl gives the status, an existing test that the verification step
would have run. Each new review could add a condition of acceptance, so a run stopped when the
reviewers' capacity to find something was not yet exhausted, not when a defect was material.

OpenAI's code review for GitHub flags only P0 and P1 issues, so that comments stay on
high-priority risks, and its guidance for review rules asks for consequential, non-obvious
invariants, the removal of rules that produce noise, and mechanical checks left to CI
(https://developers.openai.com/codex/integrations/github,
https://developers.openai.com/blog/custom-code-review-rules-for-codex). A draft pull request
cannot be merged (https://docs.github.com/en/pull-requests/collaborating-with-pull-requests/proposing-changes-to-your-work-with-pull-requests/about-pull-requests).

The rule below was agreed by the maintainer after two rounds of critique by a model of another
provider.

## Decision

### 1. What blocks
A blocking finding names the requirement or decision it breaks, its location, the condition that
triggers it, its consequence and the criterion that resolves it. A preference, a failure without
a credible causal mechanism, or a defect that exists without the change and is unrelated to it
does not block.

### 2. Priority
A blocking finding is P0 or P1. P0: a critical consequence, such as a serious security
compromise, a tenant reading another tenant's data, significant data loss or a serious
irreversible consequence. P1: a material violation of a mandatory requirement, a business
contract or an applicable architectural invariant. Anything else is non-blocking. The cycle in
which a finding is found never changes its priority.

### 3. Disposition
The reviewer gives each P0 or P1 a disposition:
- blocking: the step cannot advance;
- verification obligation, at the plan review only: the finding can be met during
  implementation without changing the approach; it carries the evidence the diff review must
  find, and the diff review is blocked while that evidence is missing;
- a P0 is always blocking.

### 4. Two cycles, the second verifies
The first cycle is a full review. The second verifies: one resolution, resolved or unresolved
with its evidence, for each of that reviewer's earlier blocking findings and, at the diff review,
for each obligation of the plan review; then the regressions the revision introduced. It is not a
second full review, but a material defect found then is still reported, with its priority.
Two cycles at most; no third pass and no AI arbiter.

### 5. After a cycle
- First cycle: a blocking finding, or an obligation without its evidence at the diff review,
  sends the artifact back for revision; otherwise the step advances, carrying its obligations.
- Second cycle: an unresolved earlier finding or obligation, a P0, a regression, or any blocking
  finding at the plan review or on an issue breakdown stops for the maintainer. At the diff
  review, a P1 that is new and not a regression opens a draft pull request whose first lines
  list the open findings with their evidence and the criteria that resolve them: an arbitration
  by the maintainer, not an accepted review. Otherwise the step advances.
- An output that fails the schema or its checks counts as one blocking finding.
- The author never dismisses a blocking finding: a disputed one stops for the maintainer.

### 6. Enforced without AI
The reviewers' output follows `.claude-context/context/ai-os/review-output.schema.json`.
`.claude/skills/fix-issue/review.sh` refuses an output whose verdict disagrees with its blocking
findings and resolutions, a P0 given as an obligation, and resolutions that do not answer exactly
the identifiers the input listed; it numbers the identifiers and the obligations, and gives the
decision of section 5 from the two outputs. The author applies that decision.

### 7. Scope
The rule applies to every agreement review: the plan and the diff in `/fix-issue`, and the issue
breakdown in `/deliver-bp`, which has no obligations and no draft: section 5's diff-review
points are replaced there by its own acceptance criteria.

## Consequences
- A plan stops only on a defect that needs another approach, or on a P0; an implementation
  detail becomes evidence the diff review checks, which the tests and step 6 also exercise.
- Some interruptions move from stopped runs to draft pull requests. The measure of #371 is
  therefore the share of issues delivered without an intermediate intervention (stops and
  drafts to arbitrate), with the review stops, the drafts, the maintainer's time on them and the
  defects the maintainer finds at merge; the review stop rate alone is not.
- A reviewer that misjudges a priority can still let a defect through to the draft or to the
  merge; the maintainer reads every pull request before merging it (ADR-ORG-004 §3).
- No required check blocks the merge of a draft that the maintainer has marked ready: only the
  maintainer can merge (ADR-ORG-006), and he is the arbiter of its open findings.
- An approval is not tied to the base commit: a rebase after the diff review re-runs the checks
  only. Recorded on #367.

## Alternatives considered
- Keep ADR-ORG-004 §2: every new finding of the second cycle stops the run, whatever it is.
- Make every new finding on an unchanged part non-blocking: would downgrade a late P0, such as a
  plan letting one tenant read another's data.
- Four severities with four dispositions, a third targeted pass and an AI arbiter: more to build
  and to calibrate before the two-cycle rule has been measured; an arbiter can find new defects
  in turn.
- A normal pull request for an open P1 at the diff review: mergeable by one click while a known
  defect is open.
- Stop on every open P1 at the diff review: keeps the work out of the maintainer's view, where a
  draft shows it with its evidence.
