# ADR-ARCH-066 — The notices' two operator alerts reach the operator as the daily ceiling's do

Status: accepted
Date: 2026-12-08
Refs: issue #275; parent #255; ADR-ARCH-055 decision 6; ADR-ARCH-062; ADR-ARCH-045 decisions 1 and 3;
ADR-ARCH-057 decision 5 (d) and (h); contract.md sections 2, 5 and 7; BP002-R15.

## Context
ADR-ARCH-055 decision 6 puts the notices (BP002-R15) and the stop codes outside the daily ceiling and the
Turnstile check, and raises two alerts to the operator: "A notice of a recovery that fails to send is
retried until the provider accepts it or the recovery has ended; any other notice is retried for 24
hours, then the operator is alerted", and "An alert to the operator is raised when the notices and stop
codes sent in a day exceed a set value (initial value 200 SMS)". It names no channel for either alert,
no guarantee of delivery, and does not say where that value is set or what exactly it counts. #275 sends
the notices and must raise both alerts.

What exists, read on 2026-12-08:
- ADR-ARCH-062 gives the daily ceiling's alerts (ADR-ARCH-055 decision 5) their channel: an e-mail to
  `Messages__OperatorEmail` through Resend, sent at least once by a scheduler job that claims in a short
  unit of work, sends outside any transaction and records in a new one, under an `Idempotency-Key` of
  the alert and the digest of its exact payload; with Resend or the address unset outside Production, a
  Warning each run and the alert kept due.
- Resend's idempotency keys (https://resend.com/docs/dashboard/emails/idempotency-keys, read again on
  2026-12-08): a key is 1 to 256 characters and is kept 24 hours; within them a request with the same
  key and payload is answered as the first was without sending again, one with another payload is
  refused 409 `invalid_idempotent_request`, and one while the first is in progress 409
  `concurrent_idempotent_requests`. The page suggests keys of the form `<event-type>/<entity-id>`.
  Unchanged since ADR-ARCH-062 read it.
- ADR-ARCH-057 decision 5 orders the locks a unit of work takes: (d) "the notice and stop-code rows of
  a recovery that it issues, verifies or updates", and (h), last, the day-wide counts.
- The operator console is not built (ADR-ARCH-050 decision 2).

## Decision
1. **The channel.** Both alerts are sent as ADR-ARCH-062 decisions 1 to 6 send the daily ceiling's: an
   e-mail to `Messages__OperatorEmail` through Resend, by the e-mail adapter of ADR-ARCH-045 decision 3,
   outside its decision 1's port; claimed by a job of the identity host's scheduler in a short unit of
   work, sent outside any transaction, recorded in a new one where its claim still holds, the claim
   lapsing after 15 minutes; at least once; counted in no ceiling; with Resend or the address unset
   outside Production, a Warning each run naming the setting, and the alert kept due.
2. **Keys and texts.** Every send of one alert goes under one `Idempotency-Key`:
   `notice-alert/<notice id>/<digest>` for a notice given up, `notice-volume-alert/<yyyy-MM-dd>/<digest>`
   for a day, the digest the SHA-256 of the exact request payload, as ADR-ARCH-062 decision 3. The subject
   and text are fixed French sentences built from values fixed for the alert only: for a notice given up,
   its identifier, its kind (the e-mail subject of contract.md section 7 for that kind), its channel and
   the date of its change; for a day, the day and the threshold it went above, as the day's row recorded
   it when the count crossed it, never the running count, which would change the payload between sends,
   nor the constant of decision 4, whose later change must not change an alert already due. Neither
   carries a contact, masked or not, an account identifier or a code: the notice's identifier is enough
   to find it. A failed alert stays due behind those never tried: its claim is set to the time of its
   failure rather than cleared, and each run claims, then sends, the alerts never tried first, then those
   whose last send failed longest ago, so that failing alerts never keep another from being sent; the
   rows are still locked in ascending order (decision 5).
3. **Which notice is alerted.** A notice sent while its recovery is pending (contract.md section 7's
   requested recovery, cancel only) is ADR-ARCH-055 decision 6's "notice of a recovery": retried until a
   provider accepts it or the recovery has ended, never given up, never alerted. Every other notice, the
   notices of a recovery's end included (took effect, stopped, cancelled, did not take effect, account
   ended), is "any other notice": once it is still unsent 24 hours after it was recorded, and no send
   holds it, it is no longer retried and its alert is due. One alert is due per notice row, that is per
   contact of a change. A notice given up whose send, made before it was given up, is accepted late is
   kept as sent, with its provider identifier; if its alert has not been sent yet, it is no longer sent,
   since the person was told: each such alert is checked again just before its send, so that an
   acceptance recorded while the run sends earlier alerts stops it too. An alert already sent is not
   withdrawn.
4. **The daily volume.** What the threshold counts: each SMS send of a notice the SMS provider accepted,
   on the UTC day it was accepted, counted durably as each acceptance is recorded, a second accepted send
   of one notice included. E-mail is not counted: it is within Resend Pro's plan (ADR-ARCH-045 decision
   3). The stop codes join the count with the recovery sub-issue that sends them. One alert is due per
   day once its count goes above the threshold. The threshold is ADR-ARCH-055 decision 6's "set value
   (initial value 200 SMS)", fixed as a constant of the code, `NoticeStore.DailySmsThreshold`, changed by
   a reviewed pull request: unlike the ceilings of ADR-ARCH-055 decision 5 it decides no spending and
   refuses nothing, so it is not a setting. Sending never reads it: a notice is sent above it.
5. **Lock order.** This reads ADR-ARCH-057 decision 5 and amends nothing. The day's count of notices is a
   day-wide count like those of (h): a unit of work takes it last, in one statement after an insert that
   does nothing on conflict, after every other row, with nothing awaited after it but the commit. A
   unit of work that claims, records or alerts notices locks its notice rows in ascending id, then
   inserts its send rows, then takes the day's count. The insert of a notice row in a change's unit of
   work creates a fresh row with no foreign key and no unique key, invisible until commit: it waits on
   nothing, and so belongs to no class. A recovery's own operations place its notices in (d).
6. **What is left to the recovery.** The two notices that carry the stop link are not sent through the
   notices of #275: the recovery sub-issues that send them decide how.

## Consequences
- ADR-ARCH-055 decision 6's alerts hold what it needs them for: the operator learns that a person was not
  told of a change of their means, and sees the volume of notices grow. A lost alert would defeat that; a
  late duplicate costs nothing.
- A provider outage of more than 24 hours yields one alert per notice it held back, each under its own
  key. A Resend outage delays these alerts with the e-mail notices they report.
- Each accepted send is kept with the provider's identifier, so a delivery status can be tied to its
  notice and account.
- No decision covers how long the notices and their recipient values are kept: the rows outlive their
  contact and their account, and nothing deletes them yet. That question is open for the maintainer.
- In Production Resend and the operator's address are required settings already (#264): no new setting.
- The scheduler's runner of the jobs that call a provider (ADR-ARCH-062 decision 2) now records the calls
  already made when a pass is interrupted, by a check that fails or by the host's stop, without the
  host's stop, then ends the pass: for every such job, the daily ceiling's alerts included, a send is
  sent again after its claim lapses only when its record itself was lost, never because the host
  stopped after it.

## Alternatives considered
- **The threshold as a setting, like the ceilings.** Not retained: a setting is read as a spending
  decision of the maintainer (`CodeCeilings__*`), and this value decides none; a constant changes only
  through a reviewed pull request.
- **Counting the notices recorded rather than accepted.** Not retained: a notice that never reaches the
  provider costs nothing, and a recorded notice retried for a day would count on the wrong day.
- **One alert per change rather than per notice row.** Not retained: a change's notices are sent, and
  fail, one contact at a time; grouping them would need a key and a payload of the group, which a late
  acceptance of one of them would change.
- **SMS to the operator, the log alone, the console.** Not retained, for ADR-ARCH-062's reasons.

## References
Read on 2026-12-08: https://resend.com/docs/dashboard/emails/idempotency-keys.
