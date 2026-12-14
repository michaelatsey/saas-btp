# ADR-ORG-012 — The plan review's second cycle carries a new P1 as an obligation, and a reviewer escalates only for a listed reason

Status: accepted
Date: 2026-12-14
Supersedes: ADR-ORG-010 §5 for the plan review's second cycle. ADR-ORG-010 and ADR-ORG-011
stay in force for everything else.
Refs: issue #432; parent #367; #371 (measures); ADR-ORG-010; ADR-ORG-011; ADR-ORG-009.

## Context
Under ADR-ORG-010 §5, any blocking finding at the plan review's second cycle stops the run for
the maintainer. Under §3, the reviewer gives a P1 that the approach can meet as a verification
obligation, and as blocking otherwise; nothing checks that disposition. ADR-ORG-011 gave the diff
review's second cycle a way on without a stop, the draft pull request, and left the plan review
as it was.

On 2026-12-14, runs stopped at the plan review's second cycle on a new P1 of the second reviewer,
with no branch and no code, each stop spending one of the issue's attempts:
- #318, attempt 1 (https://github.com/michaelatsey/saas-btp/issues/318#issuecomment-7706612899);
- #318, attempt 3, a P1 citing ADR-ARCH-034 decision 1
  (https://github.com/michaelatsey/saas-btp/issues/318#issuecomment-7708182508); #318 then
  needed the maintainer's "Run attempts granted: 1";
- #276, a P1 citing ADR-ARCH-057 decisions 4 and 5
  (https://github.com/michaelatsey/saas-btp/issues/276#issuecomment-7708053188).
#318's attempt 2 stopped on an earlier finding left unresolved and a regression
(https://github.com/michaelatsey/saas-btp/issues/318#issuecomment-7707373985): a disagreement on
the meaning of a requirement, which is the maintainer's. Frictions on #371:
https://github.com/michaelatsey/saas-btp/issues/371#issuecomment-7708356876,
https://github.com/michaelatsey/saas-btp/issues/371#issuecomment-7708110931.

A blocking finding already names its basis, a requirement or a decision (the output schema's
`basis`). That is the reference the reviewer declares, not proof that it applies or that it is
read correctly.

## Decision

### 1. The plan review's second cycle carries a new P1
A new P1 found at the plan review's second cycle that is not a regression and not escalated,
whatever disposition the reviewer gave it, is carried to the diff review as a verification
obligation: its criterion is the finding's recommendation, and it is marked with its origin,
`plan-c2`. The author meets it in the plan; the diff review verifies it as any obligation, and
ADR-ORG-011 applies if it is left without its evidence. The plan is not reviewed a third time.

### 2. What still stops
After the plan review's second cycle, a P0, a regression, an earlier finding or obligation left
unresolved, an invalid output, or an escalated finding stops for the maintainer. The author never
dismisses a blocking finding (ADR-ORG-010 §5).

### 3. Escalation
A reviewer gives a blocking finding an escalation only when no revision by the author can resolve
it and it needs the maintainer, for one of three reasons: `requirement_meaning`, the meaning of a
requirement is open; `decision_conflict`, two decisions of the repository contradict each other;
`product_choice`, a product or business choice is needed. An escalated finding stops the plan
review and the diff review at the cycle it is found in. A finding whose resolution a decision of
the repository gives is not escalated: the author applies that decision, which is not arbitrating.

### 4. Basis
A finding's basis is recorded for traceability. No rule reads it to decide.

### 5. Enforced without AI
The output schema allows `escalation` on a blocking finding only, with the three reasons, and
`review.sh check` refuses any other; `review.sh decide` gives `continue` with "carried:" lines
for the new P1s of the plan review's second cycle, and `stop` on an escalated finding;
`review.sh obligations --carry` collects the carried P1s, numbered after the obligations.

### 6. Scope
`/fix-issue`'s plan review and, for escalation, its diff review. Two cycles at most, no third
pass and no AI arbiter (ADR-ORG-010 §4). The issue breakdown review of `/deliver-bp` keeps
ADR-ORG-010 unchanged.

## Consequences
- A plan-review defect that a revision can meet no longer stops a run without code: it is fixed
  in the plan and checked on the diff.
- A carried P1 that in fact needed another approach is found at the diff review: the work done
  in between may be lost, and the maintainer arbitrates a draft rather than a stop. The measures
  of #371 follow each obligation of origin `plan-c2`: resolved at the diff review, drafted, or
  settled by the maintainer, so that the friction is shown removed and not moved to step 7.
- A reviewer may overuse escalation; the stops it causes are counted under #371 by reason.
- A divergence between the two reviewers on an earlier finding still stops for the maintainer.

## Alternatives considered
- Keep ADR-ORG-010 §5 for the plan review: stops runs on defects a revision can meet, before any
  code.
- Rate each finding on more axes (severity, solvability, impact): the same reviewer would fill
  them, and ADR-ORG-010 already set aside more severities and dispositions.
- Decide from the finding's basis: a cited decision is a declared reference, not a proof.
- Let one solution be retained when the reviewers disagree: an AI arbiter by another name,
  which ADR-ORG-010 §4 excludes.
