# ADR-ARCH-077 — The notices with a stop link are kept and retried as every notice, each send drawing a secret of its own

Status: accepted
Date: 2026-12-18
Refs: issue #281 and the maintainer's approval of this file in it
(https://github.com/michaelatsey/saas-btp/issues/281#issuecomment-7852928586); parent #309; ADR-ARCH-049
decisions 2 to 4; ADR-ARCH-055 decision 6; ADR-ARCH-057 decisions 5 and 10; ADR-ARCH-066 decisions 3 to 6;
BP-002 contract.md sections 2, 6 and 7; BP002-R11, BP002-R15.

## Context
ADR-ARCH-066 decision 6: "The two notices that carry the stop link are not sent through the notices of #275: the
recovery sub-issues that send them decide how." #281 sends the first of them, a requested recovery's notice to a
contact it suspends, or to a kept contact when it removes the stronger factor (ADR-ARCH-049 decision 2).

Two decisions pull apart:
- ADR-ARCH-055 decision 6 retries a notice of a recovery "until the provider accepts it or the recovery has
  ended", that is for up to 7 days, across restarts of the host: what a retry needs must be stored.
- ADR-ARCH-049 decision 3 stores the link's 128-bit secret "only as its SHA-256 hash": the link cannot be built
  again from what is stored.

A send can also fail without the platform knowing whether the provider took the message: an answer lost after the
provider accepted it. The person then holds a link the platform counts as never sent.

## Decision
1. **Kept and retried with the others.** A notice with the stop link is a row of `identity.notices`, of kind
   `recovery_requested_stop_link` and of the retry rule `recovery`, recorded in the request's unit of work, sent
   once it has committed, then retried by the same scheduler job until a provider accepts it or its recovery has
   ended. It is never given up and never alerted, as ADR-ARCH-066 decision 3 states for a notice sent while its
   recovery is pending. Its stored content holds every value its text names but the link. This answers what
   ADR-ARCH-066 decision 6 left to this issue: the notices of #275 could not carry a link, and are extended to.
2. **One secret per send.** Each send draws a new secret of 128 bits from `RandomNumberGenerator`, in the unit of
   work that claims the notice, and stores its SHA-256 in `identity.notice_stop_secrets`, a unique key, with the
   notice it belongs to. The secret itself is held in memory until the message is handed to the provider, and is in
   no log, no stored content and no exception the platform writes.
3. **Every secret drawn stays valid until the recovery ends.** None is replaced or voided by a later send, so the
   link of a send whose answer was lost works. This extends ADR-ARCH-049 decision 3, whose link carries "a random
   secret ... unique to that notice and contact": each secret still leads to one notice and one contact, and a
   notice may have several. The limits of ADR-ARCH-049 decisions 3 and 4 (the stop code's interval and its
   failures, the factor's failures) are kept per notice, not per secret, so several secrets multiply nothing.
4. **Its form.** 22 characters of unpadded base64url (RFC 4648 section 5), in the link's fragment,
   `<Messages:IdentityOrigin>/stop#<secret>` (ADR-ARCH-057 decision 10). The hash is taken over those 22 ASCII
   characters. contract.md section 7 bounds the link at 50 characters, so the origin holds at most 22; with a
   longer one the link is refused and the send fails, retried as any failure. The check of that bound at the host's
   start is #284's.
5. **Counted as notices.** Their accepted SMS sends join the day's volume of ADR-ARCH-066 decision 4. The stop
   codes join it with #284, which sends them.
6. **Lock order.** The notice rows a claim locks, in ascending id, then the secrets it inserts, are of class (d) of
   ADR-ARCH-057 decision 5. The insert of the notices in the request's unit of work creates fresh rows with no
   unique key but their identifier: it waits on nothing and takes no class (ADR-ARCH-066 decision 5).

## Consequences
- During a provider outage a notice gains one secret per attempt, at the pace of the retries; the rows are small
  and bounded by the 7 days of a recovery. How long they are kept after it is decided by no decision, as for the
  notices (ADR-ARCH-066, Consequences).
- The stop page (#284) finds the notice by the hash of the posted secret, in one lookup, and reads from the notice
  whether its recovery is still pending.
- A person told twice, after a lost answer, holds two links to the same stop.
- The assisted recovery's notice, the second with a stop link, uses the same mechanism once #286 adds its kind.

## Alternatives considered
- **The secret stored encrypted, so that a retry sends the same link.** Not retained: ADR-ARCH-049 decision 3
  stores the hash only, and a key able to decrypt every pending stop link would be one more secret to guard.
- **One secret per notice, replaced at each retry.** Not retained: a send accepted whose answer was lost would
  leave the person a link that stops nothing, the one case where the stop matters most.
- **The secret kept in memory across retries.** Not retained: a restart of the host would lose it, and the notice
  could no longer be sent.
- **A separate table and job for these notices.** Not retained: it would repeat the claims, the retries, the sends
  and the day's count of #275 for one kind of notice.
