# ADR-ARCH-080 — The stop page loads one script of its own, and a stop code's SMS is counted when its acceptance is recorded

Status: accepted
Date: 2026-12-19
Refs: issue #284, the maintainer's direction on the count in it (2026-12-19) and their approvals of this file
(https://github.com/michaelatsey/saas-btp/issues/284#issuecomment-7873812070 and
https://github.com/michaelatsey/saas-btp/issues/284#issuecomment-7874250892); parent #309; ADR-ARCH-049 decisions 3 and
4; ADR-ARCH-055 decision 6; ADR-ARCH-057 decisions 3, 9 and 10; ADR-ARCH-066 decisions 4 and 5; ADR-ARCH-071 decision 5;
ADR-ARCH-074 decision 7; ADR-ARCH-077 decisions 3 to 5; BP-002 contract.md sections 3.3 and 7; BP002-R11.

## Context
ADR-ARCH-057 decision 10 puts the secret of a stop link in the link's fragment, which a browser never sends, and has the
stop page post it in a request's body. Only a script can read a fragment, and ADR-ARCH-071 decision 5 gives a module's
page no script. ADR-ARCH-074 decision 7 met the same limit for the operator console and amended that decision for the
console alone.

ADR-ARCH-066 decision 4 counts the stop codes in the day's volume of SMS notices, "counted durably as each acceptance is
recorded". A notice has a row written before it is sent, which a later run reads again. A stop code does not: it is sent
while the person waits, and is never sent again by the scheduler. What "durably" asks for it was not said.

## Decision
1. **One script, the page's own.** ADR-ARCH-071 decision 5 is amended for the stop page only: it loads exactly one script,
   a constant of the module served at `GET /stop/page.js` from the identity host's origin, under `script-src 'self'`. No
   inline script, no Blazor script, no other origin. Every answer of the page, its script and its posts included, carries
   the headers of ADR-ARCH-074 decision 7 (that content security policy, `no-store`, `no-referrer`, `nosniff`), and no
   cookie. Until the script has the host's answer, the page shows one sentence, in its HTML: it is opening, and what to do if
   nothing else appears. So a browser that runs no script, or a network that loses it, shows no empty page. When the host
   gives no answer the page offers to ask again, and shows no form and states no recovery until it has one.
2. **Anonymous.** ADR-ARCH-057 decision 3 already lists the stop page among the anonymous endpoints; its script and its
   three posts join it: `GET /stop`, `GET /stop/page.js`, `POST /stop/notice`, `POST /stop/code`, `POST /stop`, all
   unversioned and absent from the OpenAPI document (its decision 9).
3. **The secret stays in the address.** The script reads the fragment and leaves it there, unlike the console's script,
   which removes its enrolment secret. A person who leaves the page to read the code on the same phone may come back to a
   page the browser loads again: without the fragment it would answer that there is nothing to stop. The secret alone stops
   nothing, and the notice the person holds already shows it. When the fragment changes in place, as a second notice's link
   opened in the same tab does, the page starts again with the new secret.
4. **The origin's bound, checked at the start.** A stop link holds in 50 characters (contract.md section 7), so
   `Messages:IdentityOrigin` holds at most 22 (ADR-ARCH-077 decision 4). A longer one refuses the host's start, naming the
   setting and never its value.
5. **How a stop code's SMS is counted** (the maintainer's decision, which reads ADR-ARCH-066 decision 4 for a stop code).
   An accepted stop code is recorded as a send of its notice, in `identity.notice_sends` under the provider's message
   identifier, and an SMS is added to the count of the UTC day of its acceptance in the same write, as a notice's is. It
   leaves the notice's own sending and retries as they are.
   - The write is tried again in process, three times and ten seconds in all, since the person waits for the answer; the
     provider's identifier keeps a try whose commit's answer was lost from counting twice.
   - If it still fails, it is logged once at Error, with the notice's identifier and the provider's message identifier only:
     no contact, no code, no secret. That acceptance stays uncounted, and the person is told that the code was sent, which is
     true.
   - Nothing is marked before the send, no job of the scheduler settles counts, nothing is reconciled with the delivery
     statuses, and no code is sent again because a count failed.

## Consequences
- The day's count can miss a stop code when the database cannot be written just after a provider accepted it, or when the
  host's process ends between the two; the second leaves no log. That is enough: the count serves one alert to the
  operator, whose threshold refuses nothing (ADR-ARCH-066 decision 4), and the log names each loss the host saw.
- The provider's message identifier is written to the log in that one case, so that the operator can find the message at the
  provider; it is neither a contact nor a secret, and contract.md section 6 does not forbid it.
- `identity.notice_sends` now holds two kinds of sends under one notice, its own and its stop codes': whether the notice was
  sent is read from the notice, never from that table. Both are erased with the notice (ADR-ARCH-079 decision 2).
- The secret stays in the history of the browser that opened the link, as the link stays in the message. It is valid until
  the recovery ends, and stops nothing without a code sent to the contact or a code of the factor.
- The script has no test in the repository's own suite beyond what the host serves: the API has no JavaScript test. The
  pull request of #284 shows it executed against the page.

## Alternatives considered
- **The secret in the path or the query, with no script.** Not retained: ADR-ARCH-057 decision 10; it would be in the logs
  of the proxy and the host.
- **The secret removed from the address, as the console does.** Not retained: decision 3's reloaded page.
- **A mark written before the send, settled by a job.** Not retained, the maintainer's decision: a state, a claim and a job
  more, for a count that only serves an alert.
- **The count corrected from the delivery statuses.** Not retained, the maintainer's decision: the statuses are optional
  (ADR-ARCH-075) and come later, on another day than the acceptance's.
