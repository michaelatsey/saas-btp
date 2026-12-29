# Scope — Phase 1 (Vertical MVP)

Status: defined (2026-06-28), perimeter and order revised on 2026-12-24, role of each application
decided by the maintainer on 2026-12-27 (section 5). This is a STEERING document
(strategy, increments, goals, metrics, risks, validation). It does NOT hold detailed feature specs:
those live in `docs/business-processes/` and `specifications/`. It does NOT hold architecture debates:
those live in `decisions/`. Vision and product principles: `product-vision.md`. Market rationale:
ADR-PROD-003.

---

## 1. Principle

Phase 1 is NOT built all at once. Its perimeter is the pilot, then the first commercial
version; it is delivered as a sequence of vertical increments. Each increment is end-to-end
(capture -> lifecycle -> offline sync -> dashboard) and ships real field value.

This protects the two biggest unknowns from being deferred: offline-first
reliability (the technical bet) and the corrective-action lifecycle (the product
differentiator).

Only the CURRENT increment is detailed below. Later increments stay one line in the
sequence table until we attack them — no upfront work on deferred increments.

---

## 2. Perimeter

| Feature | Pilot | First commercial version | Afterwards |
|---------|-------|--------------------------|------------|
| Company, site, members and invitation | yes | yes | yes |
| Withdrawal of a person's access (#166) | yes, simple | yes | yes |
| Giving, changing and withdrawing a role (BP-010), among the roles the product offers | yes | yes | yes |
| Offline capture and photos | yes | yes | yes |
| Safety audit | yes, on a fixed grid | yes | yes |
| Constats and near misses | yes | yes | yes |
| Corrective actions, verified and closed | yes | yes | yes |
| Dashboard of a site | yes | yes | yes |
| PDF audit report | yes, one template | yes | yes |
| Site journal: daily headcount, photos of delivery notes, reuse of the constats and actions already recorded | no | yes | yes |
| Daily report in PDF | no | yes | yes |
| Reminders and notifications | no | yes | yes |
| Sharing through WhatsApp | no | yes | yes |
| Multi-site view | no | yes | yes |
| A company's own audit grid | no | to confirm | yes |
| Safety briefings (sensibilisations) | no | to confirm | yes |
| Quality non-conformities | no | no | yes |
| Snag lists (réserves) | no | no | yes |
| Subcontractors | no | no | yes |
| Stock | no | no | on demand |
| Regulatory registers | no | no | on demand |
| Integrations, AI | no | no | on demand |

"To confirm" is settled with companies, not by a design. "On demand" is built only when a company asks
for it.

"Reminders and notifications" are those of the site's work, such as a deadline that passes. The codes
and security notices of an account (BP-002) are part of the pilot.

Explicitly OUT of Phase 1: workflow designer, BPMN editor, generic automation, advanced form builder,
rule engine, no-code system.

---

## 3. Increment sequence

| # | Increment | Why this order |
|---|-----------|----------------|
| 1 | **Pilot: safety constats and audit -> corrective action -> dashboard** | Market entry is safety (ADR-PROD-003); a constat carries a full lifecycle; proves offline and the corrective action at once |
| 2 | First commercial version: site journal and daily report, reminders, sharing, multi-site view | Reuses what the pilot records; gives a reason to open the application every day |
| 3 | Quality non-conformities, snag lists, subcontractors | Reuses the proven corrective actions; only the source changes |

Order is revisable on field-partner signal; the technical skeleton is identical
across increments, so resequencing is cheap.

---

## 4. Increment 1 — The pilot: safety, from the finding to its verified correction

### 4.1 Business goal

Let a site team record a safety finding, on the spot or during an audit, and drive it to
resolution, even with no network, replacing the Excel/WhatsApp/paper loop with a traceable digital one.

### 4.2 Personas

Primary — Field QHSE / Chef de chantier
- Device: Android phone or tablet, outdoor, gloves, poor/no network.
- Needs: very fast capture, minimal typing, photo-first, works fully offline; the whole of the daily
  work done from the phone, without a computer.

Secondary — Responsable QHSE / Directeur
- Device: desktop, office, good network.
- Needs: dashboard, follow-up of the findings and of their corrective actions, traceability, reporting.

### 4.3 Business value

- Replace paper/Excel/WhatsApp findings with a single traceable system.
- Stop corrective actions from being forgotten (assignment + deadline + verification).
- Keep evidence of what was seen, decided and corrected on the site. In Côte d'Ivoire, safety
  coordination is owed on a site where several companies work, and each of them writes a safety plan on
  the sites the law lists; who bears what, and what was not verified, is in ADR-PROD-003. The product
  promises no legal compliance.
- Reduce reporting time.

### 4.4 User journey

```
Open app -> choose site -> capture photo -> fill minimal constat form
        -> assign corrective action (assignee + deadline) -> done (works offline)
Later: carry out the action -> verify -> close (works offline) -> once synced, dashboard reflects it
```

The role of each application: section 5.

### 4.5 Acceptance criteria (high level)

- A constat is created and usable fully offline; survives app restart.
- It links a corrective action with assignee, deadline, status.
- The action can be progressed, verified (conforme / non conforme) and closed.
- All of it syncs reliably on reconnect; conflicts handled, no data loss.
- The safety dashboard reflects synced data, scoped per site.
- A safety audit is carried out on a fixed grid, fully offline, and gives a PDF report on one template.

Detailed field-level rules: `specifications/safety/constat.md` and
`specifications/corrective-actions/corrective-action.md` (created JIT).

### 4.6 Business constraints (domain invariants)

These are stable invariants that feed the domain model directly:

- A constat belongs to exactly one site (no cross-site constat).
- A constat of type `accident` requires a corrective action before it can become
  `resolved`.
- A constat is `resolved` only when all its corrective actions are closed.
- A `critical`-severity constat requires at least one photo (evidence).
- A constat is soft-deleted only, never hard-deleted (auditability; constat spec 3.5). Soft
  delete of any other record is decided per aggregate
  (`.claude-context/context/architecture/conventions/sql.md`, Audit / lifecycle).

Corrective-action invariants (one owner, evidence before closure, a closed action is
immutable) live in the corrective-action spec (created JIT) to avoid pre-inventing.

### 4.7 UX constraints

- Mobile-first, photo-first, minimal typing, large touch targets (gloves).
- Capture must feel instant; no blocking spinners on save (optimistic UI).
- Offline state must be visible and reassuring (queued, will sync).

### 4.8 Technical constraints / offline strategy

- Local-first writes; automatic sync on reconnect; conflict resolution; optimistic UI.
- Photos captured offline, uploaded on sync (Media context).
- Platform: the field application is on Android, the web application is online only (ADR-ARCH-059).
- How captures are kept, sent and reconciled: ADR-ARCH-082. What a device receives and when it stops:
  ADR-ARCH-083.

### 4.9 Dependencies

Increment 1 depends on:
- Access (people, organizations, workspaces and their relations; the workspace is the tenant,
  ADR-ARCH-031)
- Site (construction sites, each in one workspace)
- Offline sync infrastructure (PowerSync)
- Media storage (Supabase Storage)

### 4.10 Bounded contexts touched

`Access`, `Site`, `Safety`, `CorrectiveActions`, `Media`. Where the audit and its report belong is
settled by the design of the increment (#364).
Full decomposition: `.claude-context/context/architecture/architecture.md`.

### 4.11 Out of increment 1 (non-goals)

A company's own audit grid, any PDF other than the audit report, reminders and notifications of the
site's work, the site journal, the multi-site view, advanced search, analytics beyond the minimal
dashboard, a company's own roles (after the pilot, ADR-ARCH-095), bulk actions, quality/NC,
sensibilisations, configurable forms, electronic signature. Section 2 says which come later.

### 4.12 Definition of done

- Constat created fully offline, survives restart.
- Generates/links a corrective action (assignee, deadline, status).
- Action progressed, verified, closed.
- Reliable sync after reconnect (no loss, conflicts handled).
- Safety dashboard reflects synced data, per site.
- Audit on the fixed grid carried out offline, its PDF report produced.
- A person's access withdrawn by the company (#166).

### 4.13 Success metrics (targets to validate, not yet proven)

| Metric | Target |
|--------|--------|
| Time to capture a constat | < 60 s |
| Sync latency on reconnect | < 5 s |
| Data loss on offline/conflict | 0 |
| App usable fully offline | 100% |
| Photos eventually synced | >= 95% |

### 4.14 Validation plan

How we will know increment 1 succeeded:
- Pilot: 1 real site, ~10 users, ~2 weeks.
- Method: observe field usage, interview users, collect the success metrics above.
- Decision gate: go / adjust / pivot based on observed metrics and feedback.

### 4.15 Risks

Product risks (mitigation = field testing, user research)
- Field users may reject a tablet/phone-based flow vs paper habit.
- Per-site scoping may not match multi-site users' mental model.

Technical risks (mitigation = integration tests, spikes)
- Offline sync correctness (the core bet).
- Photo / large media upload on poor network.
- Conflict resolution semantics for safety data.
- Low-end Android: battery, storage, performance.

### 4.16 Assumptions (to revisit after first field feedback)

- Field users accept and prefer offline-first.
- The corrective-action lifecycle is the real differentiator.
- Photos are central to a credible constat.
- Per-site scoping is sufficient for increment 1.
- Safety is the fastest market entry (ADR-PROD-003).
- One audit grid is enough to start.

---

## 5. What each application is for

The web application administers, organizes and steers. The field application executes, records,
corrects, verifies and closes, with or without a network. Their platforms are in ADR-ARCH-059.

What a person may do follows from their rights, never from the device they hold. An application may
still not offer a capability.

In the pilot:

| Capability | Application |
|------------|-------------|
| Founding a company, administering it, creating a site | Web |
| Recording a finding, taking a photo, carrying out a corrective action, carrying out an audit | Field |
| Verifying and closing | Field; whether the web application offers them too is settled by #364 |
| Following the findings, dashboard | Web |

- **Account.** A person creates their account and signs in from either application, through the same
  pages (ADR-ARCH-059 decision 4).
- **No company yet.** The field application tells the person so. It leads them to the web application to
  found one; otherwise they wait for an invitation.
- **Founding from a phone.** The web application's pages for founding a company are usable in a phone's
  browser, so that nobody needs a computer to found one.
