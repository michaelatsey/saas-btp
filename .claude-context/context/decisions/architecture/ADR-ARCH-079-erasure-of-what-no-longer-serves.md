# ADR-ARCH-079 — The identity host erases code challenges, notices, delivery statuses, factor proofs and failures, recoveries and waits once they no longer serve

Status: accepted
Date: 2026-12-19
Refs: issue #406 and the maintainer's approvals of this file in it
(https://github.com/michaelatsey/saas-btp/issues/406#issuecomment-7866579768 and
https://github.com/michaelatsey/saas-btp/issues/406#issuecomment-7867141443); parent #309; ADR-ARCH-044 decision 4;
ADR-ARCH-046 decisions 2, 3 and 5; ADR-ARCH-047 decisions 1 and 3; ADR-ARCH-048 decision 6; ADR-ARCH-050 decision 4;
ADR-ARCH-056 decision 1; ADR-ARCH-057 decisions 5, 6 and 10; ADR-ARCH-066 decision 3; ADR-ARCH-075 decisions 7 and 8;
ADR-ARCH-077 decision 3; `sql.md`, "Audit / lifecycle"; BP-002 contract.md sections 2 and 5; BP002-AC-13, BP002-AC-15.

## Context
Several tables of schema `identity` keep a person's contact with nothing to end it: a code challenge holds the
normalized value of a contact whether or not an account holds it, a notice its recipient's value, a factor proof its
target, a factor failure and a recovery wait the contact of the session. `sql.md` states that personal data that must be
erased is deleted or anonymized; no decision said when. ADR-ARCH-066, ADR-ARCH-075 and ADR-ARCH-077 each record that
gap in their Consequences.

When a challenge may go is a security decision as much as one of retention: its row holds the contact's failure count
and lock, which ADR-ARCH-046 decision 5 and ADR-ARCH-047 decision 1 let nothing but a correct code return to zero.

## Decision
1. **Code challenge.** Erased when all of these hold: its consecutive failure count is zero; no lock runs; no code was
   sent to its contact in the last 24 hours. A row that never held a code, as a refused request leaves one, meets them at
   once. The 24 hours cover the code's 10 minutes, the interval and the rolling hour of ADR-ARCH-046 decision 4, and every
   replaced code, each older than the last one sent.
   - **A late code** (the maintainer's decision). The last code sent to a contact, entered after its 10 minutes and
     within 24 hours of its sending, is answered as expired and not counted, as BP002-AC-13 says. Once its challenge is
     erased, it is answered, and counted, as a wrong code. This supersedes in part ADR-ARCH-046 decision 2, whose "a code
     entered later is answered as expired" had no end. On a site with a poor network an SMS can be read hours later, even
     the next morning: "expired" makes the person ask for a new code, where "wrong" makes them try again and count
     failures.
   - **A replaced code is unchanged.** The 24 hours are those of the last code sent. A code that a newer one replaced is
     answered as expired within the rolling hour of its own sending, then as wrong (ADR-ARCH-057 decision 6, BP002-AC-15).
   - **A failure count above zero is kept, with its row, without limit of time.** Erasing it would give a fresh set of
     tries to whoever spaces them out.
   - **A hold whose row is erased under it.** A unit of work creates a contact's row if none exists, then locks it; an
     erasure can commit in between. It then inserts the row or locks the one it meets in one statement, after which no
     erasure can delete it. However many erasures come, the request is answered, as for a contact never seen, which is
     what the erased row meant.
2. **Notice.** Erased 90 days after the latest of: it was sent, it was given up, its recovery ended; with its recipient's
   values, its sends, its stop secrets and the delivery statuses of its messages. Never while:
   - it is still due: none of the three has happened;
   - its recovery is pending, even once it was sent: its stop link still works (ADR-ARCH-077 decision 3);
   - its alert to the operator is still to be sent (ADR-ARCH-066 decision 3): given up, not alerted and not accepted since;
   - a claim on it, of its send or of its alert, is running;
   - a dispute record refers to it (ADR-ARCH-050 decision 4; the maintainer's decision), for as long as that record is
     kept. No dispute record exists yet: #288, which creates them, applies this rule in the erasure.

   Why 90 days: a session lasts at most 30 (ADR-ARCH-044 decision 4), so a person whose means were changed meets the
   sign-in pages within them, and can then call the operator; the rest is margin.
3. **Delivery status.** Erased with its notice. One tied to no kept notice, a code's included, is erased 90 days after it
   was received. It is tied to a notice by its channel and its provider's message identifier, together. This extends
   ADR-ARCH-075 decision 7: the erasure is the second unit of work that touches the table. Its decision 8 holds: the
   erasure returns how many rows it deleted and nothing of them, and the architecture test that keeps every statement
   but the insert from naming the table admits these two deletes and no other.
4. **Factor proof and factor failure.** A proof is erased once used, or 5 minutes after it was given: neither serves any
   operation (ADR-ARCH-048 decision 6). A failure is erased once it counts towards no lock of ADR-ARCH-047 decision 3: it
   is as old as a session's whole life, so its session is over, and never under the 24 hours its contact's failures are
   counted over; and the contact's lock it set, if any, has ended. The account's count is ASP.NET Core Identity's
   lockout, on the account's row, which no erasure touches.
5. **Recovery and recovery wait.** An ended recovery is erased, with the contacts it removes, 90 days after its end, as
   its notices are; a pending one never. A wait is erased once it can delay no request: it counts no stop, or its last
   stop is 30 days old, after which ADR-ARCH-056 decision 1 makes it none. A request whose wait is erased under it takes
   it as decision 1 takes a challenge.
6. **The daily counts stay as they are.** `identity.daily_code_counts` and `identity.daily_notice_counts` hold no
   personal data.
7. **How, and in which order.** Five jobs of the identity host's scheduler delete the rows: the deletion is the erasure,
   with no mark and no copy. Each batch is a unit of work of its own, run again while a batch is full. It first picks at
   most 1,000 rows (challenges, waits, notices, statuses tied to no notice, or accounts) `for update skip locked`, so an
   erasure never waits on a request, and leaves a row in use to a later run; the rows that belong to a notice or an
   account it picked, however many, are then deleted under that lock. ADR-ARCH-057 decision 5 is extended, each job taking one class: the challenges (b), and the
   waits (c), each in ascending byte-wise order of the normalized value; the notices (d) in ascending identifier, then the
   rows that belong to them; the accounts (e) in ascending identifier, then their proofs, failures and recoveries. The
   statuses tied to no notice are in no class: nothing else locks them.

## Consequences
- The headers of scripts 0012, 0013, 0015 and 0016 that say no job removes these rows, or that no decision says how long
  they are kept, are superseded on that point. The scripts are applied, so they are not edited.
- A contact with a wrong code and no correct one since stays stored, whether or not an account holds it: a late code
  entered once its challenge is erased leaves such a row too. These rows accumulate without bound, and each run scans
  them. Ending a count by time would change ADR-ARCH-047; it is left to the maintainer.
- **A stop link, long after.** ADR-ARCH-057 decision 10's answer to a valid secret whose recovery took effect is bounded
  by this retention: once the recovery or the notice is erased, the secret is answered as an unknown one, that there is
  nothing to stop. A secret whose recovery is erased is answered so even while its notice is kept, by a dispute record for
  instance (#284, #288).
- A dispute opened more than 90 days after a notice ended finds no notice (#288).
- No index is added. At the ceilings of ADR-ARCH-055 (200 SMS and 1,000 e-mails with a code a day), the challenges with no
  failure number at most some 1,200 (those with one are kept, above), and the statuses a few hundred thousand over 90 days; the other tables grow with the
  changes of means. Each run scans them, which is accepted at the sizes of Phase 1. The indexes to add when a measure asks
  for them: on `code_challenges`, a partial one on a zero count; on `delivery_statuses`, one on `received_at`.

## Alternatives considered
- **A challenge erased an hour after its last code.** Enough for the interval and the hourly limit, but a code read the
  next morning would be wrong and counted. Not retained: the maintainer's decision.
- **The failure count erased after a delay.** Not retained: it changes ADR-ARCH-047 decision 1.
- **The contact replaced by a hash instead of deleted.** Not retained: a phone number is found again from its hash by
  trying them all, and nothing needs the row.
- **Insert and lock tried again a set number of times.** Not retained: enough erasures in a row would answer a request
  with a failure although no stored data is at fault.
- **`on conflict do update` as the first statement of every hold.** Not retained: it writes a new version of the row at
  every request, for a case that comes at most once a day for a contact.
- **Proofs and failures deleted by the operations that read them.** Not retained: an account that never proves again
  would keep its rows for ever.
