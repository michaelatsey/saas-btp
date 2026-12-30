---
id: domain-site
status: validated
validated_by: michaelatsey
validated_on: 2026-12-30
applies: [BP-006, INV-ACCESS-14, INV-ACCESS-18, ADR-ARCH-031, ADR-ARCH-095]
---

# Site domain

The construction sites of the product, « chantiers » in French. Every business process that creates,
reads or changes a site references the invariants below by their identifier; it never restates them.

This file holds what several processes share. A rule that only one process uses stays in that
process's `process.md`.

Bounded context: Site owns the concepts below. The workspace, and who may do or read what, belong to
Access (`docs/domain/access.md`): an act on a site follows INV-ACCESS-14, and reading follows
INV-ACCESS-18.

## Concepts

| Concept | Meaning |
|---|---|
| Site | A place of work that a company follows on the platform, known by its name. It is complete as soon as it has a name: nothing else has to be said of it. |
| State of a site | Where the works stand, as the platform records it. The state says whether the site counts as active. The one state that exists today is « En cours ». |
| Creator | The person whose request created the site. Having created a site gives no right on it. |

```mermaid
flowchart TD
  W["Workspace (Access)"]
  S["Site"]
  P["Person"]
  W -->|"holds 0..N"| S
  P -->|"created"| S
```

## Invariants

- **INV-SITE-01** — A site belongs to exactly one workspace, for its whole life.
- **INV-SITE-02** — A site is created in the state « En cours », which counts as active. Nothing
  more has to be done before safety work can be recorded against it.
- **INV-SITE-03** — A site keeps for its whole life who created it and when. Its creator is always
  the signed-in person whose request created it, and its date of creation the moment at which it was
  created: nobody supplies either, and nothing that is done later changes them.

## Who produces what

| Concept | Created by | Changed or ended by |
|---|---|---|
| Site | BP-006 | Its name: #614. No process removes a site. |
| State of a site | BP-006 (« En cours ») | #615 |
| Creator, and date of creation | BP-006 | — |
