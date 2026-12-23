# ADR-ORG-018 — A Business Process is designed with `/agent-delivery:design-bp`: two models split the feature, the maintainer answers the business questions

Status: accepted
Date: 2026-12-23
Supersedes: ADR-ORG-004 §5 (the design method's tooling); in ADR-ORG-004 §4, the form of the
validation sitting, not its owner; in ADR-ORG-004 §3, for the issues of a feature's other processes,
the condition that the Business Process is confirmed; in ADR-ORG-017 §1, the split of a feature into
Business Processes, which `design-bp` decides. Everything else in these records stays in force.
Refs: issue #532; parent #458; ADR-ORG-009; ADR-ORG-016; atseandco/agent-delivery#20, #22 and #27
(versions 1.6.0, 1.7.0 and 1.9.0).

## Context
ADR-ORG-004 §5 runs the Process-First method through the `solution-design` plugin. That plugin writes
a Specification, a Design Package and an Implementation Design, while BP-001 and BP-002 were validated
as `process.md`, `acceptance.md` and `contract.md` (`issues-convention.md` section 12), which
`/deliver-bp` consumes. Since ADR-ORG-016 the agents' tooling lives in agent-delivery, and
`design-bp` is available here since version 1.7.0 (#531).

A trial of the command on an invitation feature asked eleven questions, several of which a source or
another answer already settled. How a feature is split is a question of method, not of business: the
documents and the definition of a Business Process settle it.

## Decision
1. The Process-First method is unchanged. Its tool is `/agent-delivery:design-bp`, whose output is the
   documents of `issues-convention.md` section 12.
2. Two models decide how a feature is split into Business Processes: two independent proposals, one
   common version, one verdict, one revision at most. A defect still standing is checked at its
   source, and evidence decides. The maintainer is not asked. The split is recorded on the issue when
   there are several processes, and his comment beginning with `Split:` has it made again.
3. The issue keeps the process that carries its goal. Each other process has its own issue before any
   of them is confirmed: the open issue that carries it already, from version 1.9.0 on, or one that the
   agent opens. An issue opened by an agent gives access to no protected path (ADR-ORG-009 §4).
4. The maintainer answers one series of questions for a process, two at most, eight questions each,
   with options and a recommendation. What a source or an answer already gives is not asked.
5. A small choice is proposed instead of asked, with its reason and what another choice would change.
   It never touches a right, security, money, personal data or a legal duty, nor what people would
   lose if it changed: in doubt, it is a question. He may change it in a comment; otherwise his merge
   validates it.
6. A business rule comes from an active source, an answer, the maintainer's own words or a proposed
   choice he validated. It never comes from a model alone.
7. The maintainer validates `process.md` and `acceptance.md` by merging their pull request.
8. `contract.md` stays validated by the agreement of the two reviewers; its structural choices are
   designed first (ADR-ORG-017).
9. `solution-design` is no longer used. Its rules of derivation live in `design-bp`.

## Consequences
- The product's profile states the situations examined for every process and the technical terms its
  business documents may not hold (`business_process` in `.claude/agent-profile.json`).
- Until a pinned version writes `contract.md`, that document is written as BP-002's was, its
  structural choices through `/agent-delivery:design`.
- The maintainer archives michaelatsey/solution-design once `design-bp` has produced one validated
  process.
- The first real use, on #364, is measured: questions asked, useless ones, the maintainer's time,
  tokens.

## Alternatives considered
- Ask the maintainer to approve the split: one more stop, on a question the documents settle.
- Align `solution-design` on the three documents: two plugins to maintain, and a second path to Codex.
- Keep writing these documents in a conversation, as for BP-001 and BP-002: the maintainer carries
  each exchange between the models.
