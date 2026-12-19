# ADR-ARCH-078 — Code pairs per factor request: at most 10, refused 422 for `codes` before any is read; a refused request leaves no empty challenge row

Status: accepted
Date: 2026-12-19
Refs: issue #469; parent #255; #278 and #280 (the three routes), #463 (where the gap was found); BP-002
`process.md` (TSK-5, BP002-R3, BP002-R7, Open questions), contract.md §3.2; ADR-ARCH-040 decision 4;
ADR-ARCH-046 decision 2; ADR-ARCH-047 decision 1; ADR-ARCH-048 decisions 1 and 4; ADR-ARCH-057 decisions 5
and 6; ADR-ARCH-076.

## Context
`POST`, `PUT` and `DELETE /api/v1/me/factor` take a code for every contact of the account as
`{ "contact", "code" }` pairs. At main b1a5dc7 nothing limits their number (`EveryContactCodes.Read`), and the
code challenge of every pair read is held before the account's row, which creates the row of a contact that
never asked for a code (ADR-ARCH-057 decision 5, class (b)). The codes are then verified in the body's order,
up to the first fault. One signed-in request can therefore create and lock as many challenges as its body
names, and the rows of the pairs after the first fault stay, empty.

ADR-ARCH-076 does not bound them: it refuses a request only once its client address has 100 counted wrong
codes in the hour, and a request whose first fault is an expired code, or a contact already locked, counts none.

`process.md` describes an account with two contacts and leaves open "Whether an account may hold more than two
contacts"; the code sets no limit on them.

## Decision
0. **Status.** Accepted in the pull request of #469; the maintainer's review before the merge is the
   control (ADR-ORG-004 §4).
1. **At most 10 pairs.** A body of the three routes carries at most 10 pairs. The number leaves room for five
   times the contacts the process describes, and every code of the body lives 10 minutes (ADR-ARCH-046
   decision 2) and must be live with the others, asked for and typed by the person: more is not a practical
   request. It bounds a request, not an account: no limit on contacts is decided here, and the open question
   stays open.
2. **Above it.** 422, validation problem details whose `errors` names `codes` alone, with its one message "At
   most 10 codes are accepted." (ADR-ARCH-040 decision 4, ADR-ARCH-057 decision 6). It is decided on the number
   of pairs, before any is read, so whatever the pairs are, a malformed first one included, and with the body's
   checks, before the pending recovery's 409 (contract.md §3.2, the order of checks). No challenge is held, no
   code verified and no try reserved.
3. **A refused request leaves no empty challenge row.** When the verification ends with a fault, each challenge
   row the request created and that holds no code, no failure and no lock is deleted, in the same unit of work,
   before the account's row. A row that existed before is never deleted. What can stay is one row, that of the
   pair whose wrong code was counted (ADR-ARCH-047 decision 1). Without a fault, every pair had a live code, so
   no row was created. The rows deleted are of class (b) and already held: ADR-ARCH-057 decision 5's order is
   unchanged.
4. **Unchanged.** ADR-ARCH-046's, ADR-ARCH-047's and ADR-ARCH-076's limits; the first fault answered; a pair for
   a contact the account does not hold, which proves nothing and is not used; the other routes that take codes,
   which take a fixed number of them.

## Consequences
- One request holds at most 10 challenges and leaves at most one new row.
- An account that held more than 10 contacts could not register the factor, nor replace or remove it with codes,
  until it removed some; a proof of the factor still replaces or removes it. If the open question of
  `process.md` is answered above 10, this maximum is revisited with it.
- The time a refused request takes depends on how many of its contacts already had a challenge row: each of the
  others costs an insert and a delete. As nothing is left, the same body can be timed again, where the rows kept
  before this decision allowed one measure only. A row says that a code was once asked for or tried for that
  contact, not that an account holds it. contract.md §4 compares the status, the headers and the body, not the
  time; this exposure is stated, not closed, here.
- No schema change and no setting; the OpenAPI document is unchanged, the three operations already declaring
  their 422.

## Alternatives considered
- **The number of contacts the account holds.** Rejected: it reads the account before the challenges, races with
  an addition, and refuses bodies accepted today, with a pair the account does not hold.
- **Two pairs.** Rejected: it would settle the open question of `process.md` by the way.
- **A limit on the contacts of an account.** Rejected for the same reason.
- **Keeping the empty rows, bounded by the maximum.** Rejected: up to nine rows per request, without limit on the
  requests when the fault is not counted, against contract.md §3.2's "A refusal writes nothing of the operation",
  while `ICodeChallengeRepository.ForgetCreatedAsync` (#276) already deletes such a row safely.

## References
- BP-002: `docs/business-processes/BP-002-access-platform/process.md`, `contract.md`.
- ADR-ARCH-040, ADR-ARCH-046, ADR-ARCH-047, ADR-ARCH-048, ADR-ARCH-057, ADR-ARCH-076:
  `.claude-context/context/decisions/architecture/`.
