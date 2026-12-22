# ADR-ARCH-082 — Offline capture: a journal of business operations on the device, one receipt per operation, changes set aside rather than overwritten, photos sent apart

Status: accepted
Date: 2026-12-22
Refs: issue #516, parent #364; its design record (ADR-ORG-017), choices D1 to D3:
https://github.com/michaelatsey/saas-btp/issues/516#issuecomment-7956382396 (decisions and checks V1 to
V10) and https://github.com/michaelatsey/saas-btp/issues/516#issuecomment-7956382869 (rejected options,
evidence, assumptions); the maintainer's answers:
https://github.com/michaelatsey/saas-btp/issues/516#issuecomment-7957185974; #519; ADR-ARCH-018;
ADR-ARCH-032; ADR-ARCH-033; ADR-ARCH-034; ADR-ARCH-035; ADR-ARCH-037; ADR-ARCH-040; ADR-ARCH-051;
ADR-ARCH-059.
Extends: ADR-ARCH-040 (refusals that carry a stable `type`).

## Context
The field application is an Android application with a local database synchronized by PowerSync, one
encrypted database per person; every write reaches the source database through the platform's API
(ADR-ARCH-059 decisions 2 and 10). Each capture has one author, sent and shown for that person only
(ADR-ARCH-051). How captures are sent, repeated, refused and reconciled was open
(`architecture.md` sections 5 and 8), and every field process relies on it.

A person decides offline on data that may be stale, and the answer to a send can be lost. The nine
results expected are listed in #516. Claude and Codex designed the subject together and signed D1 and
D2; D3 waited for one business answer, now given. D4 (what a device receives) is designed again in #519;
D5 (where PowerSync runs) waits for facts about the server.

The behaviour of Android, Expo and PowerSync cited in the record comes from their documentation and
source code. Nothing was run on a device or against a PowerSync service: the checks do it.

## Decision

### 1. The device keeps a journal of operations
- A capture or a change is a business operation: a UUIDv7 identifier, the author, the workspace, the
  target's identifier, the payload, the API major it was captured for, the time, the operations it
  depends on, its state. It is written in one local transaction to a local-only table of the person's
  encrypted database, before the screen confirms it.
- The synchronized tables are never written locally: a screen shows their rows plus the unfinished
  operations. An applied operation stays shown until the synchronized row reaches the version that the
  API returned.
- Signing out disconnects and never clears the journal (ADR-ARCH-051 decision 2).

### 2. One sender
- `uploadData` is the only sender, one run at a time. PowerSync calls it; the application calls it too,
  at start, on foreground, on reconnection, after a capture and from a background task.
- PowerSync's own upload queue only wakes the sender, and is emptied first: it never blocks.
- Operations go to each module's ordinary endpoints, in order for one record, several records in
  parallel. An operation leaves only once those it depends on are applied.
- 401: one refresh, then everything waits for the same person's sign-in. No network, 408, 429 and 5xx:
  retried without limit, from 5 seconds up to 15 minutes, shown as in difficulty after 24 hours. 400,
  403, 404, 409 and 422: refused.
- A refused operation stays on the device with its reason, its dependents wait, the others continue. Its
  author corrects it with a new operation on the same record, or discards it. A refusal that carries a
  reason has a stable problem `type`; an unknown one shows a generic text.

### 3. One receipt per operation
- Each module keeps a receipt per operation: the operation's identifier, its author, the target, the
  outcome, the resulting version, and no workspace data. Receipt, effect, change record (section 5) and
  outbox row commit in one transaction. A repeat returns the recorded outcome.
- A receipt is readable by its author alone, so that a lost answer is recovered even after an access
  ended. Receipts are not purged.
- A stored operation is sent to the API major it was captured for. A major is retired only as
  ADR-ARCH-018 decision 3 says, and never within 90 days of its last call, three session lives. Its
  routes then answer 410; the operation stays visible, and the updated application converts it under the
  same identifier.

### 4. Records of two modules that depend on one another
For a constat and its corrective actions, as long as Safety and CorrectiveActions are separate modules:
1. The constat declares its actions (action, workspace, constat, author) in Safety, which publishes each
   declaration through its outbox (ADR-ARCH-032 decision 1, ADR-ARCH-034 decision 4).
2. CorrectiveActions stores the declaration, and creates an action only when the author's request
   matches it. Not arrived yet: 503 with the type `effect-awaited`, retried. Different: 422.
3. An action's closure is published back. Safety allows `resolved` only when every declared action has
   its matching closure. Declaration and resolution change the same aggregate, whose version puts them in
   order.
So no action exists undeclared, and a late event delays `resolved` and nothing else. The declaration is
a business link, never an authorization: `may_act_in` is checked on every request. The relay and the
consumers run under a role of their own, without `bypassrls` and without a subject, with policies on
these infrastructure tables only: the first case that ADR-ARCH-033 decision 4 left open.

### 5. A change is applied whole, or set aside and kept
- An operation that changes fields carries, for each, the value the person saw and the new one, and the
  value seen of every other field its contract names as its basis. The API compares them with the current
  record, in the module's transaction.
- All equal, or already at the new value: applied, under the aggregate's invariants. One differs:
  nothing of the operation is applied, and it is recorded as set aside, answered 200 with that outcome.
  An operation that only adds carries no basis.
- The order is that of reception, never the device's clock.
- Each module keeps an append-only change record: operation, record, author, times, outcome, and per field
  the values seen, proposed and current. The web application writes through the same operations.
- An open set-aside change is synchronized with its record, so that everyone there sees the
  disagreement. Settling it is a new operation that names it. Who may settle it is a right that the
  process states (#364); until then nobody can.

### 6. Photos
- A photo is compressed to at most 2 MB and stored in the person's encrypted database, in the same
  transaction as its reference, before it is shown as taken.
- The record's operation carries the identifiers and SHA-256 of its photos; Media receives them as in
  section 4. Photos leave one at a time beside the records, which never wait for them.
- Media checks the caller, `may_act_in` and the declaration, stores the file in a private Supabase
  Storage bucket at a path that holds its hash, create-only, then checks the access again and records it
  as received. No transaction stays open during the storage call.
- The device deletes unsent bytes only when the received row has synchronized, or when their author
  discards them.
- A photo taken and named in a `critical` constat, but not yet received, satisfies "at least one photo":
  the others see the constat at once, marked as waiting for its photo (the maintainer, 2026-12-22). #364
  may still require the photo before `resolved`.

### 7. Verification
The design record's checks V1 to V10 are the criteria. An issue that builds a part of this decision names
those it covers on a line `Implements design: ...`, and they are verified on its diff (ADR-ORG-017).

| Expected result (#516) | Reached by | Checks |
|---|---|---|
| 1. Usable at once, survives a restart | Sections 1 and 6 | V1, V8 |
| 2. Sent without the person, exactly one effect | Sections 2 and 3 | V1, V2 |
| 3. Dependent records linked | Section 4 | V3, V4 |
| 4. No change lost without a trace | Section 5 | V5, V6 |
| 5. A refusal kept, shown, not blocking | Sections 2 and 3 | V2, V7 |
| 6. A photo never holds back its record | Section 6 | V8 to V10 |
| 7. What a device receives | Not decided here: #519 | |
| 8. The person sees what waits and what was refused | Sections 1 and 2 | V2, V7 |
| 9. 30 days offline, an earlier version | Sections 3 and 5 | V1, V5 |

## Consequences
- One mechanism for every field process: a process states its operations, their basis fields and who
  settles a disagreement, not how they travel.
- Limit, from Android and Expo's documentation: once the person has killed the application, nothing is
  sent until they open it again.
- The first event between modules brings MicroKit.Messaging into `libraries/` (ADR-ARCH-035 decision 2,
  ADR-ARCH-037), and its relay's role.
- No real data is synchronized before #519 is decided and shown to work.
- Three assumptions are to be established first, each with its fallback in the record: PowerSync's adapter
  lets the application keep binary data in the same database and transaction; that database stays fast on
  the low-end device; Supabase offers a server credential limited to Storage. Without the last, Media
  stops for a new decision.
- Erasing personal data, and how long another person's captures stay on a shared device, remain rules to
  state (`sql.md`, Audit / lifecycle; ADR-ARCH-059 decision 10).

## Alternatives considered
- **Write to the synchronized tables and send PowerSync's queued row changes.** A write at the front holds
  back later writes and newer data, a refused change disappears at the next synchronization, and the row
  change loses the intent.
- **Last write wins, or an automatic merge by field.** The platform would settle a safety disagreement.
- **Compare the aggregate's version alone.** It rises for any change of the aggregate, so unrelated changes
  would conflict and people would learn to dismiss conflicts.
- **Apply the fields that agree.** Half of one decision could be committed, in a combination its author
  never chose.
- **CorrectiveActions reads Safety synchronously.** Needs an exception to ADR-ARCH-034 decision 4 that a
  retryable answer makes unnecessary.
- **PowerSync's attachment queue.** Alpha for JavaScript when read, and its page does not mention
  encryption.
- **Hide a critical constat until its photo arrives.** Can hide a danger from the site for hours.
