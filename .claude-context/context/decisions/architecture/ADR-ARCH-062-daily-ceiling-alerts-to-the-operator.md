# ADR-ARCH-062 — The daily ceiling's alerts reach the operator by e-mail, at least once

Status: accepted
Date: 2026-12-05
Refs: issue #269; parent #255; ADR-ARCH-055 decision 5; ADR-ARCH-050 decision 1; ADR-ARCH-045
decisions 1 and 3; ADR-ARCH-057 decision 5 (h).

## Context
ADR-ARCH-055 decision 5 alerts the operator when a route's daily ceiling of codes reaches 50 % and
when it reaches 100 %, "so that the operator sees the volume grow and the maintainer can decide on the
ceiling the same day". It names no channel, and no guarantee of delivery. #269 counts the codes per
route and per UTC day in `identity.daily_code_counts` and must send these alerts.

What exists, read on 2026-12-05:
- The operator is reached by a phone number and an e-mail address, configuration of the identity
  service (ADR-ARCH-050 decision 1): the identity host's settings `Messages__OperatorPhone` and
  `Messages__OperatorEmail`, contract.md section 7's `{tél}` and `{e-mail}`.
- The identity host sends e-mail through Resend (ADR-ARCH-045 decision 3), behind the one delivery
  port of ADR-ARCH-045 decision 1, which sends a person's codes and notices to a contact.
- The identity host's scheduler runs its jobs every minute, each in a unit of work of its own
  (contract.md section 5).
- Resend's idempotency keys (https://resend.com/docs/dashboard/emails/idempotency-keys): a send with
  an `Idempotency-Key` header, 1 to 256 characters, is kept 24 hours; within them a request with the
  same key and payload is answered as the first was without sending again, one with another payload is
  refused 409 `invalid_idempotent_request`, and one while the first is in progress 409
  `concurrent_idempotent_requests`. Resend treats a request as the same only for the same key and the
  same payload (https://resend.com/blog/engineering-idempotency-keys).
- The day-wide counts are class (h) of ADR-ARCH-057 decision 5: locked last, nothing awaited after them.
  A code request locks its route's count of the day.
- No operator console exists yet (ADR-ARCH-050 decision 2).

A send and the record that it was sent cannot commit together: the provider is outside the
transaction. One of the two orders has to be chosen: an alert possibly lost, or an alert possibly sent
twice.

## Decision
1. **The channel.** Each alert is an e-mail to the operator's address, `Messages__OperatorEmail`,
   sent through Resend: the e-mail is the alert, and the only channel. Its subject and text are fixed
   French sentences built from the route, the day and the threshold alone, values fixed for the alert,
   so that every send of one alert from one sender to one recipient carries byte-identical content.
   Besides it, the code request that reaches a threshold logs a Warning, a diagnostic record naming the
   route, the day, the threshold, the day's count and the ceiling then in force, never a contact. That
   Warning is not the alert channel: it is written before the counting unit of work commits, and may
   repeat when that unit of work rolls back and a later request crosses the threshold again.
2. **When.** The statement that counts a code request marks, on the day's row, each threshold the new
   count reaches (half the ceiling, then the ceiling), a refusal at the ceiling included, with its time;
   a mark is never cleared, so that a ceiling changed during the day erases no alert due. A job of the
   identity host's scheduler takes, at each run, every marked threshold not yet sent, in three steps:
   it claims them in a short unit of work of its own, which commits; sends each outside any
   transaction; then records, in a separate unit of work, each sent one as sent and each failed one as
   unclaimed. A record or a release applies only where the alert's claim still holds the lease time
   that run set: once a claim has lapsed and another run has claimed the alert again, the first run's
   late outcome changes nothing. No count row is locked, and no connection is in a transaction, while
   Resend answers, so that a code request never waits on a send (ADR-ARCH-057 decision 5 (h)). One whose send fails stays
   due and does not hold back the others. A past day's count is deleted only once none of its alerts is
   due.
3. **At least once.** The operator is alerted once at 50 % and once at 100 % of each route's daily
   ceiling; a duplicate is possible only after 24 hours of failed recording, or when the sender or the
   operator address changes while an alert's record is lost. The job sends, then marks the alert sent in a statement that sets the mark only
   if it is still unset. A send that fails is unclaimed and sent again by the next run; a send whose
   record is lost with its unit of work stays claimed until its claim lapses, 15 minutes after it was
   made, and a later run sends it again. Every send of one alert goes under the same `Idempotency-Key`,
   `ceiling-alert/<route>/<yyyy-MM-dd>/<50|100>/<digest>`, the digest the SHA-256 of the exact request
   payload (sender, recipient, subject and text): one key never carries two payloads. Within Resend's
   24 hours a resend is not sent again. A change of sender or operator address is a deliberate act of
   the maintainer: a retry after it goes to the new address under a new key, rather than to an address
   just replaced. Changing the e-mail provider reopens this guarantee: it holds as long as the provider
   deduplicates by key and payload.
4. **Not a code.** An alert is counted in no ceiling and refused by none.
5. **Unset settings.** Where Resend or the operator's address may be unset (outside Production), no
   alert is claimed or sent: each run with an alert due logs a Warning naming the setting, and the
   alert stays due until it can be sent.
6. **Relation to the delivery port.** ADR-ARCH-045 decision 1 sends every code, notice and stop code
   through one port; an alert is none of these: it is the operator's, has no contact and no message of
   contract.md section 7, and is the one send that carries an idempotency key. It is sent by the e-mail
   adapter of ADR-ARCH-045 decision 3 itself, which stays the only code that knows Resend: switching the
   e-mail provider still changes that adapter and its configuration alone, and reopens decision 3 above.

## Consequences
- The alert holds what ADR-ARCH-055 decision 5 needs it for: the operator sees the volume grow, and the
  maintainer can decide on the ceiling the same day. A lost alert would defeat that; a late duplicate
  costs nothing.
- In Production the operator's address and Resend are required settings already (#264): the alert
  needs no new setting.
- A Resend outage delays the alert, never drops it; each failed send is logged meanwhile.
- The day's counts of past days stay in `identity.daily_code_counts` while an alert of theirs is due.
- contract.md section 5's "resets the daily counts at midnight UTC" is realised by rows keyed by the
  UTC day: a new day counts from zero in a row of its own, and the scheduler's job prunes past days'
  rows once none of their alerts is due. contract.md is not changed by #269.
- The identity host's scheduler runs a second kind of job, one that calls a service outside the
  database in three steps (claim, call, record), besides the jobs that run in one unit of work.

## Alternatives considered
- **At most once (mark, then send).** Rejected by the maintainer: a send that fails after the mark
  loses the alert, which is what the operator relies on.
- **SMS to the operator's phone.** Not retained: an SMS is spent on the ceiling's own channel, which an
  attack on the ceiling fills, and needs Twilio's registered sender, not yet available in staging.
- **The log alone.** Not retained: the operator does not read the identity host's log; ADR-ARCH-055
  decision 5 alerts the operator.
- **The operator console.** Not available: the console is not built (ADR-ARCH-050 decision 2).

## References
Read on 2026-12-05: https://resend.com/docs/dashboard/emails/idempotency-keys;
https://resend.com/docs/api-reference/emails/send-email; https://resend.com/blog/engineering-idempotency-keys.
