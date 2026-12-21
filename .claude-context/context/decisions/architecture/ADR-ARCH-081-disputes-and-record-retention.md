# ADR-ARCH-081 — Disputes named by contact, subject and date, and the 2-year retention of the records held by the database

Status: accepted
Date: 2026-12-21
Refs: issue #288, the maintainer's decisions in it and their approvals of this file
(https://github.com/michaelatsey/saas-btp/issues/288#issuecomment-7914307751 and
https://github.com/michaelatsey/saas-btp/issues/288#issuecomment-7914922091); parent #310; ADR-ARCH-050 decisions 2 to 5;
ADR-ARCH-053 decisions 1 and 3; ADR-ARCH-057 decision 5; ADR-ARCH-075 decisions 7 and 8; ADR-ARCH-079 decisions 2 and 7;
BP-002 process.md TSK-8, acceptance.md BP002-AC-60, contract.md sections 3.4, 5, 7 and 9.

## Context
ADR-ARCH-050 decision 3 keeps the disputes and the assisted recoveries' records append-only, decision 4 keeps them 2
years after their outcome, then has the scheduler delete them, and decision 5 asks for tests of the grants and of that
deletion. ADR-ARCH-050 decision 2 lets the console read the notices and delivery statuses of the account a recorded
dispute's notice names, and of no other. No document said how the operator names the notice a person disputes, what
retention `identity.assisted_requests` has (it records no outcome, #286), or how the database keeps a record from being
deleted by anything but the retention, since the retention job runs as `saasbtp_identity`, the role of every request
(ADR-ARCH-053 decision 1), and no `security definer` function is admitted (decision 3). ADR-ARCH-079 decision 2 left to
#288 the rule that a notice is not erased while a dispute record refers to it.

## Decision
1. **A dispute names its notice by contact, subject and date** (the maintainer's decision 1). The operator enters the
   contact that received the notice, its subject and the `{date}` it shows. The dispute is recorded against that
   contact's matching notice, the latest by `event_at`, then id, if several match. If none matches, nothing is recorded
   and the console says so. Nothing of any account is shown before a dispute is recorded (ADR-ARCH-050 decision 2).
   The contact is read as every held contact is, and matched on its normalized value. The subjects offered are the
   distinct e-mail subjects of contract.md section 7's notices, each once, each standing for the kinds it labels:
   « Récupération demandée » labels both `recovery_requested_stop_link` and `recovery_requested_cancel_only`, so the
   operator never names an internal kind. The date is entered as a minute in UTC, rendered as every message renders
   `{date}`, and compared with the notice's stored `content ->> 'date'`, which every notice kind holds.
2. **The dispute record** (ADR-ARCH-050 decision 3): `identity.dispute_records`, one row per dispute: the notice, a
   foreign key on delete restrict; what the person reported, 1 to 1,000 characters; the path directed, one of
   `remove_contact` (TSK-4), `self_service_recovery` (TSK-6) and `assisted_recovery` (TSK-9); the operator, with no
   foreign key as in DbUp 0019; when. The console writes this row and nothing else: no means, no recovery, no session.
3. **The requests' retention** (the maintainer's decision 2): each row of `identity.assisted_requests` is deleted 2 years
   after its `requested_at`, whether or not it began a recovery, as a dispute is 2 years after its own date.
4. **The recipients are masked** on the read of a recorded dispute, as contract.md section 7 masks a contact (the
   maintainer's decision 3).
5. **Deletion held by the database** (the maintainer's decision on the stop of #288's first attempt). No role of its own
   for the job, no `security definer`: ADR-ARCH-053 decisions 1 and 3 are unchanged. `saasbtp_identity` keeps select,
   insert and delete on the three record tables, never update. The delete policy of each table admits, for every
   connection of that role, only a record past its 2 years by the database's own clock, the calendar counted in UTC
   whatever the session's time zone (`((now() at time zone 'UTC') - interval '2 years') at time zone 'UTC'`): a dispute
   by its `recorded_at`, a request by its `requested_at`, and each row of an assisted recovery's record once its
   recovery's outcome row is so dated. A pending recovery's record, which has no outcome row, is never admitted. These
   policies replace DbUp 0019's, which admitted any row; 0019 is applied and is not edited (DbUp 0021 drops and replaces
   them). A source-level architecture test holds that only the retention job's code deletes from the three tables, and
   that no code removes, updates or bulk-changes their record types through Entity Framework. This is how ADR-ARCH-050
   decision 5 verifies decision 3. **Residual risks**: code running as `saasbtp_identity` can delete a record already past
   its 2 years; the architecture test, not the database, keeps that code to the retention job. It reads the SQL text of
   the modules and hosts, in any case and across lines, and Entity Framework's generic methods; SQL built by
   concatenating its words, and Entity Framework's untyped forms (`Remove(object)`, an entry set to deleted), it does
   not read. And the dates the
   policies count from are written by the application, from its clock, which the insert policies do not bound: a record
   written while that clock was behind, or written back-dated, is admitted for deletion that much earlier. Bounding the
   written dates by the database's clock is not decided here.
6. **An assisted recovery's record is deleted whole** (the maintainer's decision). The job selects finished recoveries by
   their outcome row and deletes every row of each in one statement. A deferred constraint trigger
   (`after insert or delete`, `deferrable initially deferred`, `for each row`; its function security invoker, with an
   empty `search_path`, PUBLIC executing it not) refuses at commit a deleted row whose recovery still has a row, and an
   outcome row whose recovery has no requested row. A pending recovery's single requested row is admitted.
7. **The retention job.** One scheduler job deletes at each pass, oldest first, at most 1,000 disputes, 1,000 requests and
   1,000 assisted recovery records (up to 2,000 rows), the batches counting records, not rows. The cutoff is the
   application's clock less 2 calendar years; the database bounds it with its own, so a record the policy refuses is not
   deleted and counts nothing. Each pass is a unit of work; the job runs again while one kind deleted a full 1,000 records.
   A plain `delete`, no `for update skip locked`: no update is granted, nothing locks those rows, and the scheduler runs in
   one instance. It runs immediately before the notices' erasure, so a notice a deleted dispute held is erased in the same
   run once past its 90 days. No index on the dates is added, for ADR-ARCH-079's reasons; an index on
   `dispute_records (notice_id)` serves the erasure's check and the foreign key's.
8. **The notices' erasure applies ADR-ARCH-079 decision 2** and extends decision 7: its pick skips a notice a dispute
   refers to. A dispute committed after the pick took its snapshot and before it locked the notice is not seen by the
   pick; the erasure therefore reads again, once its batch is locked, which of its notices a dispute refers to, in a
   statement of its own that sees that commit, and erases only the others, with their sends and statuses. Once the notice
   is locked, a dispute's insert waits on it and then fails on the foreign key, answered as no notice matching.
9. **Lock order** (extends ADR-ARCH-057 decision 5): a dispute's insert takes its notice's row in class (d), the foreign
   key's key share, and nothing else. The retention job takes no class.
10. **The console reads the delivery statuses** of the disputed account's notices (extends ADR-ARCH-075 decision 8): one
    select, joined by channel and the provider's identifier, that shows them to the operator and decides no answer of
    BP-002. No other statement reads them.

## Consequences
- The console gains `GET /console/disputes`, `POST /console/disputes` (201 with the dispute's page, 404 when no notice
  matches, 422 for a field) and `GET /console/disputes/{id}` (404 with no body for an unknown, deleted or malformed id),
  under the console's policy, absent from the OpenAPI document.
- A dispute record keeps its notice, and with it the notice's recipient and statuses, for 2 years, beyond the 90 days of
  ADR-ARCH-079 decision 2.
- A test that clears the notices clears the disputes first as the superuser: the policy keeps a young dispute from the
  identity role, and the foreign key keeps its notice.
- The legal conformity of the 2-year period stays deferred (contract.md section 10).

## Alternatives considered
- **A role of its own for the retention job, or a `security definer` function** that alone deletes: refused by the
  maintainer; the first needs a protected path and a second connection string, the second is forbidden by ADR-ARCH-053
  decision 3.
- **The policies on the application's clock or on `now()` in the session's time zone**: the first lets a clock running
  ahead at deletion delete a young record; the second moves the cutoff with a session's time zone. Both refused. A
  clock running behind when the record is written is the second residual risk of decision 5.
- **Batches counted in rows**: a boundary could split an assisted recovery's two rows across two transactions. Refused.
- **The operator choosing the stored kind**: it would ask for a distinction no message shows. Refused for the subject.
