# ADR-ORG-011 — The diff review's second cycle drafts its open P1s and does not re-ask settled obligations

Status: accepted
Date: 2026-12-14
Supersedes: ADR-ORG-010 §4 and §5, for the diff review's second cycle only. ADR-ORG-010 stays
in force for everything else, the plan review and the issue breakdown review included.
Refs: issue #423; parent #367; #371 (measures); ADR-ORG-010; ADR-ORG-009.

## Context
Under ADR-ORG-010 §5, the second cycle of the diff review stops for the maintainer on an
unresolved earlier finding or obligation, and opens a draft pull request only for a P1 that is
new and not a regression. Under §4, each reviewer resolves every obligation of the plan review
again in that cycle, including those it resolved in the first.

A stop at step 7 of `/fix-issue` leaves the change uncommitted in the agent's workspace, since
step 8 commits after step 7, and counts as one of the issue's attempts
(`.claude/run-bounds.json`). A draft pull request shows the same open findings with the work
pushed, and cannot be merged until the maintainer marks it ready
(https://docs.github.com/en/pull-requests/collaborating-with-pull-requests/proposing-changes-to-your-work-with-pull-requests/about-pull-requests).
ADR-ORG-010 already rejected stopping on every open P1 at the diff review because it "keeps the
work out of the maintainer's view, where a draft shows it with its evidence".

Observed after ADR-ORG-010 (frictions on #371):
- #273: the second reviewer resolved obligation O5 in the diff review's first cycle and marked it
  unresolved in the second, the code it concerns unchanged; the run stopped and the maintainer
  arbitrated (https://github.com/michaelatsey/saas-btp/issues/273#issuecomment-7659972035).
  The same reviewer's answers vary on identical inputs
  (https://github.com/michaelatsey/saas-btp/issues/396#issuecomment-7496693968).
- #315 and #414: the diff review's second cycle stopped on one unresolved obligation, the rest
  approved (https://github.com/michaelatsey/saas-btp/issues/315#issuecomment-7498876311,
  https://github.com/michaelatsey/saas-btp/issues/414#issuecomment-7657797571).

## Decision

### 1. What the diff review's second cycle asks
Each reviewer is asked its own earlier blocking findings and the obligations of the plan review
that it did not resolve in the first cycle. An obligation it resolved then is not asked again;
a revision that breaks it is a regression, which the second cycle looks for (ADR-ORG-010 §4).
After an invalid first-cycle output, every obligation is asked again. An obligation is resolved
when each reviewer has resolved it, in the first cycle or the second.

### 2. After the diff review's second cycle
- A P0, new or earlier, a regression, or an output that fails the schema or its checks stops
  for the maintainer.
- Any other open P1, whether new, an earlier finding left unresolved or an obligation left
  without its evidence, opens the draft pull request of ADR-ORG-010 §5: an arbitration by the
  maintainer, not an accepted review.
- Otherwise the step advances.

### 3. Enforced without AI
`review.sh ids` gives each earlier finding with its priority; `review.sh pending` gives, for one
reviewer, the obligations its first-cycle output did not resolve; `review.sh decide`, given the
identifiers files of the second cycle, reads the priority of an identifier left unresolved:
P1 at the diff review goes to the draft, and any other or missing priority stops.

### 4. Scope
The diff review's second cycle in `/fix-issue`. The plan review and the issue breakdown review
of `/deliver-bp` keep ADR-ORG-010 §4 and §5 unchanged.

## Consequences
- An open P1 at the end of the diff review no longer costs an attempt nor leaves the work in a
  workspace: the maintainer reads it in a draft with its open findings.
- A reviewer no longer re-judges an obligation it already accepted on unchanged code; a
  revision that breaks it is still caught as a regression.
- More issues may reach the maintainer as drafts rather than stops; the measure of #371 counts
  both as intermediate interventions (ADR-ORG-010, Consequences).
- A reviewer that marks an open defect P1 when it is P0 lets it reach a draft rather than a
  stop; the maintainer reads every pull request before merging it (ADR-ORG-004 §3).

## Alternatives considered
- Keep ADR-ORG-010 §5: stops runs whose diff is otherwise approved, with the work unpushed.
- Ask every obligation again in the second cycle (ADR-ORG-010 §4): lets the variance of one
  reviewer reopen an obligation on unchanged code.
- Apply the same rule to the plan review: a plan's open P1 may need another approach, which a
  draft cannot carry; ADR-ORG-010 keeps the plan's stop.
