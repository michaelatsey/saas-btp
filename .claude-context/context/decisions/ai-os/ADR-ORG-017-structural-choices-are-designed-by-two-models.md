# ADR-ORG-017 — Structural choices are designed by two models before the plan, and a technical disagreement on the plan no longer waits for the maintainer by default

Status: accepted
Date: 2026-12-22
Supersedes: at the plan review of `/agent-delivery:fix-issue`, ADR-ORG-010 §4 (no third pass) and
§5, and ADR-ORG-012 §2, for an earlier P1 left unresolved at the second cycle or disputed by the
author; at every agreement review, ADR-ORG-010 §5 for the first output of a call that fails its
checks. ADR-ORG-010, ADR-ORG-011 and ADR-ORG-012 stay in force for everything else.
Refs: issue #511; parent #458; atseandco/agent-delivery#11 (the design command); #371 (measures);
ADR-ORG-004; ADR-ORG-009.

## Context
Codex enters a run as a reviewer: it judges a plan that is already written, against criteria
(`AGENTS.md`). Nothing asks it for a better approach. On #318, reviewed plans kept building the
sign-in pages as HTML strings; the form finally chosen, ADR-ARCH-071, came from an exchange between
two models that the maintainer carried by hand.

A trial on 2026-12-22 replayed four past decisions with the two models designing together. The
substance held in three of four. None was signed: all eight verdicts were "concrete problem", about
details, with no way to carry them further.

The command built from that result, `/agent-delivery:design`, is on atseandco/agent-delivery's `main`
since 9bac866 (version 1.4.0). Its one real run replayed the trial's fourth decision, the limit on
code tries per client address: four of five choices were signed, with the figure ADR-ARCH-076 had
retained, 100 wrong codes an hour; the fifth asked the maintainer to accept a security exposure.

From 2026-12-08 to 2026-12-22, 23 stops were declared on this repository's issues with the reason
"review". Since 2026-12-15, after ADR-ORG-011 and ADR-ORG-012, there are two, both on an earlier P1
of the second reviewer left unresolved at the plan review's second cycle
(https://github.com/michaelatsey/saas-btp/issues/284#issuecomment-7873981384,
https://github.com/michaelatsey/saas-btp/issues/288#issuecomment-7914656570). Two earlier stops came
from an output that failed its checks while the other reviewer approved
(https://github.com/michaelatsey/saas-btp/issues/275#issuecomment-7523715250,
https://github.com/michaelatsey/saas-btp/issues/272#issuecomment-7655840613).

## Decision

### 1. A structural choice is designed by two models, before the plan
A choice is structural when it shapes a Business Process, a contract or a decision record, or when
several issues will reuse it. It goes through `/agent-delivery:design`: two independent answers, one
common proposal, one signature of the same version by both. An issue that applies a decided model
keeps the plan review alone.

### 2. A verdict is about the approach
A design fails only when it does not reach the stated end state, breaks a constraint or an active
decision, or rests on a false fact. A defect that can be corrected without changing the approach is
a check: the issue that implements the choice carries it as a verification obligation, up to the
diff review.

### 3. A signed choice is reopened only on a new fact
A plan or diff review checks that the change follows the signed record and meets its checks. It
reopens the choice only on a fact the record did not have, which the finding names. Preferring
another option is not one.

### 4. An earlier P1 left unresolved, or disputed, at the plan review
When a reviewer leaves its earlier P1 unresolved at the second cycle, the author revises the plan to
the finding's own criterion, if that breaks no active decision, and that reviewer checks this single
point once. If it is still unresolved, or if the author disputes the finding with evidence:
- the choice is local and reversible: the reviewer's criterion is carried to the diff review as an
  obligation, and the pull request states the disagreement in its first lines;
- otherwise the choice is put on hold with both positions, and the run stops.

This is one targeted check, not a third review, and no model arbitrates. A P0, a regression or an
escalated finding still stops (ADR-ORG-012 §2 and §3). The diff review keeps ADR-ORG-011, and the
issue breakdown review of `/deliver-bp` keeps ADR-ORG-010.

### 5. A reviewer's output that fails its checks
The call is made once more, with the check's error. A second failure counts as one blocking finding
(ADR-ORG-010 §5).

### 6. What stays the maintainer's
A business or product rule, two active decisions that contradict each other, an irreversible action,
a serious security consequence, spending, a protected path (ADR-ORG-009 §4) and every merge. He
receives one question, the options, their consequences and a recommendation.

## Consequences
- Codex contributes to the choice while changing it costs a page, not a branch.
- A design cost 15 to 21 minutes and 200,000 to 395,000 Codex tokens in the trial, and 26 minutes and
  397,311 tokens in the command's real run: it is kept for structural choices.
- Two signatures are not proof. The diff review, the tests and the maintainer's reading stay.
- The gain on stops is small, since two remain in a week, and section 4 would not have released
  #288, which needed a protected path. The gain expected is in the choices; #371 follows it.
- Sections 4 and 5 take effect with the agent-delivery version that implements them, once this
  repository pins it. Section 3 needs `AGENTS.md` to say it.

## Alternatives considered
- Let the reviewer propose better options during the plan review: mixes a judge and an author, and
  brings back reviews that end when the reviewer runs out of remarks (ADR-ORG-010, Context).
- A third model as arbiter: excluded by ADR-ORG-010 §4, and nothing shows it would judge better.
- Always take the safest option on a disagreement: a structural choice made that way would be copied
  by later issues.
- Put every disagreement on hold: stops work over choices that one commit can undo.
