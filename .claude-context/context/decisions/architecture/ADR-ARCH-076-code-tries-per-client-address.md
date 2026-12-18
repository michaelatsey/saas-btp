# ADR-ARCH-076 — Code tries per client address: at most 100 wrong contact codes an hour from one address, across contacts, refused before any challenge with the lock's answer

Status: accepted
Date: 2026-12-18
Refs: issue #439; parent #255; #413 and #318 (where the gap was found and left to this issue); BP-002
`process.md` (TSK-2, BP002-R2, BP002-R3), contract.md §3.1, §3.2 and §4; ADR-ARCH-046; ADR-ARCH-047
decisions 1, 3 and 4; ADR-ARCH-048 decisions 1 and 4; ADR-ARCH-049; ADR-ARCH-055 decisions 4 and 7;
ADR-ARCH-057 decisions 5 and 6; ADR-ARCH-059 decisions 4 and 8; ADR-ARCH-073.

## Context
Each contact is locked for 15 minutes at each 10 consecutive wrong codes (ADR-ARCH-047 decision 1),
so one contact can be tried at most 960 times a day. Nothing limits one client address trying codes
for many contacts: from one address, each contact gives 10 guesses per 15 minutes, and anyone can lock
as many contacts as they name. A wrong code is counted even for a contact that never asked for a code
(`CodeChallenge`: a code that matches no code held raises the failure count). The maintainer decided
on 2026-12-14, at #318's first stop, that a limit on code tries per client address would be delivered
before production, by this issue; the protections in force for the pilot are ADR-ARCH-055 decision 4's
per-address limit on code requests, the Turnstile check on every code request and the contact's lock.

The code at main b6fc0cf: every route that takes a contact code verifies it through one handler,
after holding the contact's challenge, which creates the challenge's row when none exists
(ADR-ARCH-057 decision 5, class (b)). The routes delivered: the sign-in pages' code step (TSK-2,
ADR-ARCH-059 decision 4), the creation flow's second contact (ADR-ARCH-073), adding, changing and
removing a contact, and registering, replacing and removing the factor with a code for every contact
(contract.md §3.2; ADR-ARCH-048 decisions 1 and 4). The stop at sign-in and the recoveries take contact
codes too and are not delivered yet. Every route answers the first faulty code of a request and verifies
none after it (contract.md §3.2).

## Decision
1. **What is counted.** Each wrong code that ADR-ARCH-047 decision 1 counts against a contact, the one
   that locks it included, on every route that takes a contact code, against the client address the
   identity host reads for the request (ADR-ARCH-055 decision 7, or the decision that replaces it; this
   ADR does not decide how the address is read). Not counted: a correct code; an expired, used or
   replaced code; a try on a locked contact; a malformed code; a try this limit refuses; a code of the
   stronger factor (ADR-ARCH-047 decision 3); a stop code of the stop page (ADR-ARCH-049, outside the
   locks by ADR-ARCH-047 decision 4). Counting the event the contact's lock counts keeps the two in
   step, and leaves the correct codes of people sharing an address uncounted.
2. **The limit.** At most 100 counted wrong codes within any rolling hour from one address: exact
   times, no window cut in segments, a place freed one hour after the wrong code that took it, as
   ADR-ARCH-055 decision 4 counts code requests. The count is kept in the identity host's memory, in
   its single instance; more instances would need a shared store. An IPv4-mapped IPv6 address counts as
   its IPv4 address; requests with no address count together under one key (fail closed). The value is
   decision 4's 100 code requests an hour, sized for many people behind one carrier-grade NAT address,
   so that their typing errors do not reach this limit before their code requests reach that one.
3. **Above the limit.** A try is refused before any challenge of the request is held: no challenge row
   is created or read, no code is verified, and nothing is counted, neither against a contact (its
   failure count and its lock stay as they are) nor against the address. The answer is the route's
   answer to a locked contact: 429 with `Retry-After` and "Too many attempts." on the API (ADR-ARCH-057
   decision 6: "A lock or a limit"); on the sign-in pages, the locked contact's text with when to try
   again. Its time is the moment the address's oldest counted wrong code leaves the hour; when none is
   counted, requests in progress holding every place (decision 4), an hour from the refusal, although a
   place may be given back sooner. It depends on the address alone, so the whole response is the same
   for every contact, whether or not an account holds it and whether or not it is locked (BP002-R2,
   contract.md §4). A signed-in operation keeps its order of refusals (contract.md §3.2): the refusal is
   answered where the codes are. An operation proved by the stronger factor instead of a code verifies
   no contact code, and this limit does not apply to it.
4. **One reservation per request.** A request that verifies contact codes reserves one place for its
   address before it holds any challenge; the reservation counts towards the limit until it is counted
   or freed, however long the request takes, so that neither concurrent requests nor a late one can pass
   the limit. A request counts at most one wrong code: every route answers the first faulty code and
   verifies none after it, and the identity host refuses to verify another code in a request after a
   counted wrong one. The reservation becomes the wrong code's place when the wrong code is counted,
   from the wrong code's instant, so that it counts for the whole hour after it; once the request's last
   code is verified with none counted, the reservation is freed, so that what the request does next
   (waiting for an account's row, sending its notices) keeps no place from others at the address; it is
   freed with the request at the latest. A count stands when the request's unit of work rolls back (fail
   closed), as a permit of ADR-ARCH-055 decision 4 does.
5. **Composition.**
   - ADR-ARCH-047 decision 1: unchanged below the limit. Above it, the address's refusal comes first and
     no contact is touched, so a refused try never counts towards a contact's lock.
   - ADR-ARCH-055 decision 4: a separate count. A code request is not a code try; neither limit counts
     the other's events, and a request refused by one is not counted by the other.
   - ADR-ARCH-055 decisions 1, 5 and 7, and ADR-ARCH-046: unchanged.
6. **The exposure that remains.**
   - From one address, at most 100 guesses an hour across every contact, 2,400 a day, against the 10^8
     codes of ADR-ARCH-046: below one chance in 40,000 a day for a given live code.
   - Locks: at most 10 contacts locked an hour from one address when they start with no failure; at most
     100 when each already holds 9 consecutive failures from earlier tries.
   - Many addresses (a botnet, an IPv6 client rotating within its prefix) are bounded per address only;
     the contact's lock and ADR-ARCH-055's protections on code requests remain.
   - People behind one address that an attacker also uses share its 100: they can be refused for up to
     an hour, with the lock's answer, as for decision 4's limit.
   - The web application's BFF: ADR-ARCH-059 decision 8 makes every operation that needs a code wait, on
     the web application, for the ADR amending ADR-ARCH-055 decision 7 (#321). At main b6fc0cf the BFF
     (`apps/web/src/server/bff/forward.ts`) refuses to forward the code requests, not the code tries:
     adding, changing and removing a contact, registering, replacing and removing the factor. Forwarded
     without the browser's address, they would count against the BFF server's one address, and one
     signed-in web account could make every web user's code tries refused for up to an hour. The web
     application is not deployed yet; before it is, #321 has to carry the browser's address for these
     routes as well as for the code requests, or the BFF has to refuse them.
7. **Verification.**

   | Requirement | Verification |
   |---|---|
   | The limit on every route that takes a contact code | Above the limit, the sign-in pages' code step, the creation flow's second contact, adding, changing and removing a contact and registering, replacing and removing the factor with codes are refused with the lock's answer; below it, unchanged |
   | The same answer for every contact | Whole responses compared above the limit for a contact an account holds and one none holds |
   | A refused try counts nothing | The contact's failure count unchanged and no challenge row created; the address's count unchanged |
   | What is counted | A wrong code and a locking wrong code counted; a correct, expired, used, replaced, malformed or locked-contact try not counted; a request with two wrong codes counts one |
   | Another address | Not affected by an address above the limit |
   | Concurrency | Parallel reservations never admit more than the limit; a request in progress past the hour keeps its place |
   | The place given back | After correct codes, the address's place is free before the request ends |
   | The hour after the wrong code | A wrong code counted a minute after its reservation keeps its place until an hour after the wrong code |
   | Every route admits | Verifying a code in a request that reserved nothing fails |

## Consequences
- The count is in memory: a restart or a redeployment of the identity host gives every address a fresh
  100. Accepted, as for ADR-ARCH-055 decision 4's limit.
- A route that takes a contact code and is delivered later (the stop at sign-in, the recoveries)
  reserves before holding its challenges; verifying without the reservation fails, so it cannot go
  unlimited by omission.
- No schema change and no new setting.

## Alternatives considered
- **Counting every code entered.** Rejected: the correct codes of people behind one NAT address would
  use the limit up, and a correct code reveals nothing to bound.
- **Checking the limit without a reservation, and counting after.** Rejected: concurrent requests
  would all pass the check together.
- **Refusing after the challenge is held.** Rejected: the refusal would create an empty challenge row
  for a contact that never asked for a code, against contract.md §3.2's "A refusal writes nothing of
  the operation".
- **Keying IPv6 addresses by their /64 prefix.** Not chosen: ADR-ARCH-055 decision 4 keys code requests
  by exact address, and one key for a prefix that a carrier shares among its customers would refuse all
  of them together. Revisited if tries from rotating IPv6 addresses are seen.
- **A shared store.** Not needed with one instance, as for decision 4.
- **A lower limit.** Traded against the NAT case of decision 2; the contact's lock already bounds each
  contact.

## References
- BP-002: `docs/business-processes/BP-002-access-platform/process.md`, `contract.md`.
- ADR-ARCH-046, ADR-ARCH-047, ADR-ARCH-048, ADR-ARCH-049, ADR-ARCH-055, ADR-ARCH-057, ADR-ARCH-059, ADR-ARCH-073:
  `.claude-context/context/decisions/architecture/`.
