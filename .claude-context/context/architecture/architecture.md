# Architecture

Status: initial decomposition (2026-06-28). Living document — evolves as increments
ship. Steering: docs/product/scope-phase-1.md. Decisions: ../decisions/decisions-index.md.

> Backend: .NET 10 modular monolith — Hexagonal, DDD, CQRS, built on the MicroKit
> ecosystem. Not microservices (CLAUDE.md 20). Contract boundary: OpenAPI
> (ADR-ARCH-018). Naming: conventions/naming.md.

---

## 1. Bounded contexts

### Platform
- **Access** — the people, organizations and workspaces of the product, and the ownership,
  membership and workspace access that tie them (`docs/domain/access.md`, ADR-ARCH-031).
  The workspace is the tenant. Authentication itself is the identity provider's; Access holds
  the profile that projects a person. Foundational: every other context assumes a signed-in
  person acting in a workspace.

### Domain
- **Site** (Chantier) — a construction site and what is scoped to it. A site belongs to
  exactly one workspace (ADR-ARCH-031). Foundational alongside Access.
- **Safety** — safety audits, sensibilisations, constats (incident / accident /
  dangerous situation). Source of safety findings.
- **Quality** — quality audits, non-conformities. Source of quality findings.
- **CorrectiveActions** — the issue -> action -> validation -> closure lifecycle.
  Transversal and SEPARATE (removed ADR-ARCH-002, tag `archive/pre-reset`). Consumes findings
  from Safety and Quality;
  owns the corrective-action entity and its state machine.
- **Workforce** — daily labor tracking.
- **Stock** — site stock (deliveries, withdrawals, thresholds).
- **Reporting** — daily reports, weekly objectives, blocking points, and operational
  dashboards (read-models projected from other contexts).

### Cross-cutting supports
- **Media** — photos, signatures, attachments. Stored in Supabase Storage, referenced
  by id from other contexts (no binary coupling).
- **Notifications** — reacts to integration events (reminders, critical-severity
  alerts). Nothing depends on Notifications; it only consumes.

### Not bounded contexts (architectural concerns, not domains)
- Offline sync (PowerSync) — device <-> database synchronization.
- Outbox/Inbox messaging (MicroKit.Messaging) — inter-context communication.

---

## 2. Inter-context communication

- Contexts do NOT reference each other directly. They communicate via integration
  events through the outbox/inbox pattern (MicroKit.Messaging), at-least-once with
  idempotent handlers; an outbox is introduced with the first event a consumer needs
  (ADR-ARCH-032).
- Authorization across contexts: every policy on workspace data calls its context's own
  `<context>.may_act_in(workspace_id)`, which delegates to `access.may_act_in`, published by
  Access; no context reads another's tables (ADR-ARCH-032, ADR-ARCH-033). What a person may do in a
  workspace is asked the same way: Access also publishes `access.may_in_workspace(permission,
  workspace_id)`, and `access.hold_rights()`, which holds the person's rights until the write, with
  `access.rights_key(profile_id)`, the key of that lock. A context that asks a permission calls
  functions of its own schema that delegate to them (ADR-ARCH-095 section 5, ADR-ARCH-096 decision 1).
  Site's are `site.may_act_in(workspace_id)`, `site.may_in_workspace(permission, workspace_id)`,
  `site.hold_rights()` and `site.may_read_site(workspace_id, site_id)`, which alone decides who reads a
  site and delegates to `access.may_act_in` until #609 gives its rule.
- Extraction: every context shares one database today, and any context can be moved out as a
  service with its own storage. No foreign key crosses schemas; a reference to another
  context's record is its identifier; the functions of a context that delegate to Access are the
  only ones to replace when it moves out (ADR-ARCH-033, ADR-ARCH-095 section 10).
- Example (increment 1): Safety raises `SafetyConstatRaised` -> CorrectiveActions
  reacts to create/track a corrective action; CorrectiveActions raises
  `CorrectiveActionDue` -> Notifications schedules a reminder.
- Shared identity: workspace data carries `workspaceId` (Access, the tenant); site data also
  carries `siteId` (Site).
- Media and Notifications are referenced/triggered by id and events, never by direct
  domain coupling.

> Two distinct sync layers — do not conflate:
> - PowerSync = client device <-> Postgres (offline-first field data).
> - MicroKit.Messaging = context <-> context inside the backend (outbox/inbox).

---

## 3. Dependency rules

- Access and Site are foundational; domain contexts depend on them for scoping, not
  the reverse.
- CorrectiveActions depends on no domain context at compile time — it reacts to
  events from Safety and Quality (inversion via integration events).
- Notifications and Media are sinks: consumed by others, depend on no domain context.
- No circular dependencies. Any new inter-context dependency is recorded as an ADR.

---

## 4. Modular monolith mapping

- One bounded context = one module in the .NET modular monolith.
- Each module: three projects, `SaasBtp.<Context>.Domain`, `.Features` (vertical slices, an
  endpoint calling its handler, no mediator) and `.Adapters` (port implementations and the
  module's single entry point), with its tests in the module's `tests/` folder; beyond that, a
  module's internal design is its own (ADR-ARCH-034).
- MicroKit, copied into `libraries/` when a work needs it, from the latest commit of MicroKit's
  `main` (ADR-ARCH-035, ADR-ARCH-037):
  - Domain, Result — every module.
  - Persistence (EF Core, PostgreSQL) — repositories, unit of work, the interceptors of
    ADR-ARCH-033.
  - Messaging — integration events, with the first event a consumer uses.
  - MediatR and Tenancy are not copied (no mediator, ADR-ARCH-034; isolation by row level
    security, ADR-ARCH-031); Auth and any other library only when a decision needs it (ADR-ARCH-035).
- Audit fields and soft delete follow `sql.md` (Audit / lifecycle) and `naming.md`; this file
  sets no rule of its own on them.

---

## 5. Offline-first / sync strategy

- Local-first writes on the field client; automatic sync on reconnect; optimistic UI.
- PowerSync synchronizes the field client with Postgres (Supabase).
- Captures and changes: business operations journaled on the device, sent to the modules' ordinary
  endpoints, with one receipt per operation (ADR-ARCH-082 decisions 1 to 3).
- Conflict resolution: a change is compared with the values its author saw, then applied whole or set
  aside with both versions (ADR-ARCH-082 decision 5).
- Photos: kept in the person's encrypted database, sent apart (Media); they never hold back their record
  (ADR-ARCH-082 decision 6).
- What a device receives: the rows of the workspaces its person may act in, through one access rule; it
  stops when the access or the session ends, and synchronization stops by itself while replication is
  stalled (ADR-ARCH-083).
- Platform of the field client: an Android application on React Native and Expo, with PowerSync's
  React Native SDK; one encrypted local database per person on the device (ADR-ARCH-059 decisions 2
  and 10). Increment 1's field capture ships on Android; the web application is online only.

---

## 6. Deployment topology

- Coolify project `saas-btp`, with production and staging environments.
- The surfaces and where each lives (ADR-ARCH-059 decision 1):
  - `apps/api` (.NET): the API host and the identity host, which also serves the sign-in pages and
    the operator console;
  - `apps/web`: the product's web application, Next.js on a Node.js server in a container, its
    server the BFF of ADR-ARCH-059 decision 6;
  - `apps/site`: the marketing site, a Next.js static export;
  - `apps/mobile`: the Android field application (Expo); its build and distribution are chosen when
    it is scaffolded (ADR-ARCH-059 decision 2).
- Each surface deploys through its own pipeline.
- Data: Supabase (Postgres + Auth + Storage). Infra config under `infra/`.

---

## 7. Increment 1 — contexts in play

`Access`, `Site`, `Safety` (constat), `CorrectiveActions` (lifecycle), `Media`
(photos). Quality, Workforce, Stock, Reporting are NOT built in increment 1, nor the
reminders and alerts of `Notifications` (`docs/product/scope-phase-1.md`, section 2). Where
the pilot's safety audit and its PDF report belong is settled by its design (#364).

---

## 8. Open decisions

| Decision | ADR |
|----------|-----|
| Market entry = Safety first | ADR-PROD-003 (decided) |
| CorrectiveActions as a separate context | removed ADR-ARCH-002 (tag `archive/pre-reset`), not re-decided |
| Field client platform (Android on Expo, with PowerSync) | ADR-ARCH-059 (decided; the question of the removed ADR-ARCH-003, tag `archive/pre-reset`, is settled) |
| Offline conflict-resolution strategy for safety data | ADR-ARCH-082 (decided) |
| What a field device receives, and when it stops | ADR-ARCH-083 (decided) |
| Where PowerSync runs | #516, choice D5 of its design record (open) |
