# ADR-ARCH-096 — Creating a site: a lock on a person's rights, a refusal that lists sites, and a name left in view

Status: accepted
Date: 2026-12-30
Refs: issue #167; its design record (ADR-ORG-017):
https://github.com/michaelatsey/saas-btp/issues/167#issuecomment-8209703938 (choices D1 to D4, checks V1 to
V12) and https://github.com/michaelatsey/saas-btp/issues/167#issuecomment-8209704279 (rejected options, evidence,
assumptions); the maintainer's answer to Q9:
https://github.com/michaelatsey/saas-btp/issues/167#issuecomment-8210034241, and the comment that completes it:
https://github.com/michaelatsey/saas-btp/issues/167#issuecomment-8210596727; BP-006 `process.md` and `contract.md`.
Extends: ADR-ARCH-033 decisions 1 and 2; ADR-ARCH-034 decision 4; ADR-ARCH-040 decision 1; ADR-ARCH-064 decision 7; ADR-ARCH-090
points 2 and 6; ADR-ARCH-095 sections 5 and 10.

## Context
BP-006 creates the first site. Its contract says what the operation does. Four of its choices bind later work, or need
a decision record by an earlier decision, and are taken here:

- ADR-ARCH-095 section 5 asks for a shared lock on a person's rights, with a key of its own, and gives neither the key nor
  the function that takes it. A module calls only functions of its own schema, and ADR-ARCH-034 decision 4 wants a
  decision for each synchronous call between modules.
- BP006-R6 warns a person before creating a second site of the same name, and lets them open the first. The refusal then
  has to say which sites, and ADR-ARCH-040 wants a decision for a field that it does not name.
- BP006-R10 says that a typed name is gone when somebody else signs in on the same browser. A window left in view has to
  notice it first. ADR-ARCH-090 point 2 accepts that moment for a founding only.
- BP006-D1 asks for the lowest identity level. ADR-ARCH-038 decision 6 then accepts a recent token only, and ADR-ARCH-090 point 6
  refreshes one for a founding only.

Claude and Codex signed decisions 1 and 2 (choices D2 and D3 of the record). Decision 3 is the maintainer's: their answer to
Q9, completed on 2026-12-30, while the contract was reviewed, by the limit on an answer to a creation (the second comment of Refs).
How the pages keep that answer is not a new design: decisions 3 and 4 apply to a second form what ADR-ARCH-090 points 2 and 6 decide
for the first, and say each difference with its reason. What the two models left unsigned, choice D4, is the coordination
of the windows: it stays open, and nothing here settles it. Nothing here is built.

## Decision

### 1. The lock on a person's rights
Two transaction-scoped advisory locks of PostgreSQL, in the space of two-integer keys, which never meets the `bigint`
keys of ADR-ARCH-054 decision 5:

| Key | Stands for |
|---|---|
| `(96, 0)` | What the offered roles allow |
| `(95, k)`, `k` the last 4 bytes of the person's profile identifier, as an `integer` | The rights of one person |

- **Functions.** Access publishes `access.rights_key(profile_id)`, the one definition of `k`, and
  `access.hold_rights()`, which takes both locks shared for the caller, `(96, 0)` first, and says whether the caller has a
  profile. A module calls its own `<module>.hold_rights()`, which delegates to it. All are `security invoker`,
  granted to `saasbtp_api` only.
- **An act that asks a permission and withdraws nothing** calls `<module>.hold_rights()` in a statement of its own, before it asks anything,
  and asks in later statements. In one statement with the question, the lock would not help: the answer would come from
  before the wait. A caller without a profile takes part in no workspace, and nothing more is asked for them: a profile
  created meanwhile would not be locked.
- **A withdrawal**, meaning every transaction that ends or narrows a role, a membership, an access or an ownership (#164,
  #166, BP-005, BP-008, BP-010), takes, before it asks or writes: `(96, 0)` shared; then, in ascending order, the
  distinct keys of the people it concerns, exclusive for each person whose rights it changes, shared for its author unless
  they are one of them. Each key is taken once, in the strongest mode it needs. This is its only way to take these locks: it
  never calls `hold_rights`, which would take its author's key out of that order.
- **A product script that narrows an offered role** starts with `(96, 0)` exclusive.
- **What gives a right** is not settled here: ADR-ARCH-095 section 5 stands as written, and the process that gives a role or an
  access says how it takes the lock of its author and of the person it concerns.
- The order of the commits decides. A withdrawal committed first is seen; an act that holds the lock first is finished
  before the withdrawal.
- Nothing outside the database is called while the lock is held.

**Why neither an event nor a local copy** (ADR-ARCH-034 decision 4): both would let a withdrawn right last.
**Transactions**: the lock belongs to the module's own transaction, which writes in one module. **Availability**: a failure to
take the lock refuses the act, as a failure to ask does. **Extraction**: the function is replaced with the three of
ADR-ARCH-095 section 5, by the decision that moves the module out.

### 2. A refusal that lists the sites of the same name
The creation of a site answers 409 in two cases, told apart by the `type` of their problem details, a relative reference
like the `permission-required` of ADR-ARCH-095:

| `type` | Says | Fields beyond those of ADR-ARCH-040 |
|---|---|---|
| `reference-in-use` | The reference is in use, and nothing of what uses it | None |
| `same-name` | The person reads sites of this name in this workspace | `sites`: at most the 10 most recent, each `id`, `name`, `createdAt` |

`sites` holds only what the person already reads. No other answer gains a field.

### 3. What a window left in view may show
The maintainer accepts for sites what they accepted for a founding: between a sign-out, or another person's sign-in, and
the reaction of a page still in view, the first person's sites, and the name they were typing, can stay on the screen. It
lasts for a moment, or until the next answered check when the page got no message; without a connection, until one is
answered. They were in view before. Signing in and signing out do not change.

So ADR-ARCH-090 point 2, "A change of person in the same browser", applies to every page that shows a site or
the form of a creation, with these differences, which BP006-R10 asks for since it ends a creation with the session:

- **The pages compare the session, not the account.** The same person signing in again types the name again.
- **What was typed is erased**, and not only hidden, when a check finds nobody signed in, and at a 401.
- **The check asks the API**, so that a session ended from another device is found too. That call takes time, and somebody else can
  sign in meanwhile. So the server reads the session in its own store once more after the API's answer, and answers with nothing awaited
  in between. A session that is no longer there is not confirmed: a sign-in deletes the one that the browser had.
- **Sites are shown under a check too.** The web application's server gives them with the digest of the session that they were read
  under, and the page shows them once a check confirmed that same session. A read is not a check.
- **An answer to a creation waits for a check.** It is shown when a check begun after it arrived was answered with the session that
  sent it, and the page noticed no newer message nor change of visibility since.

The maintainer accepts the limit of that last rule, in the comment that completes Q9. If somebody else signs in after the server answered the check, and the
page missed the message, the answer to the first person's creation may be seen until the next answered check, as what was
already on the screen may. Nothing is ever sent under the second person.

The server gives the page a digest of the
session's identifier, with a label of its own; it is neither the identifier nor the key under which the
store keeps the session.

Not decided: a coordination of the windows that leaves no such moment. The two models did not sign one (choice D4), and
none is built.

### 4. The token of a creation
The creation of a site asks for an identity level, so the API accepts only a recent token for it (ADR-ARCH-038 decision 6). The web
application's server refreshes one for each sending, with the steps and the limits of ADR-ARCH-090 point 6. Point 6's "every other
operation keeps today's rule" now means every operation but these two.

This extends ADR-ARCH-064 decision 7: the generic forward also refuses `POST sites`, compared as it compares the two operations of a
founding. A creation goes through its own route only, which compares the session and refreshes the token. The rest of that decision stands.

**A 401 of the API does not say that the session ended.** The API gives the same one to a token that it refuses for another reason,
such as its age or a clock set apart. Only a refused refresh says that the session is over, as point 6 has it. Point 6 leaves that refresh
to the next sending. For the creation of a site, the server makes it at once, within the time left of the route: refused, the page gets
401; any other outcome, or no time left, is the 503 of point 6. The creation is not sent a second time. The check of decision 3 treats
a 401 of the API in the same way: a refused refresh is a session that ended, and anything else is a check without an answer. The
reason: a creation of a site ends with its session (BP006-R10), and the person is then asked to sign in again (BP006-AC-16), while what
they typed must not be erased when their session lives.

## Consequences
- The first withdrawal (#164, #166) is tested with a creation held open, in both orders. Nothing in the database forces a
  later process to take the lock.
- Two people whose keys are equal wait for each other, and nothing else.
- `apps/web/CLAUDE.md` gains the session's digest as a second exception to what a page may hold, with the delivery that builds it.
- A page that shows sites depends on the announcements between pages that #601 builds.
- To test on Chrome for Android, Safari on iOS and a desktop browser: two windows side by side, a page hidden then visible
  again, and a page restored by the browser's history.

What reopens it: Site or Access leaving the shared database; an act that must call something outside the database while it holds
the lock; withdrawals that wait noticeably; a way to change the session's cookie without a page of the product; the
maintainer accepting no moment at all.

## Alternatives considered
- **The permission in the insert policy alone** (decision 1). Rejected: a withdrawal committed between the insert and the commit
  does not stop the site, as an experiment on PostgreSQL 17.6 showed.
- **The account lock of ADR-ARCH-054** (decision 1). Rejected: ADR-ARCH-095 asks for a key of its own, every request of the
  person would wait, and two administrators withdrawing each other would block each other.
- **A key made from the account's identifier** (decision 1). Rejected: whoever withdraws a right knows a person by their
  profile and cannot read their account's identifier.
- **200 for a confirmation to give** (decision 2). Rejected: 200 already means that the site is given, and nothing was created.
- **A 409 without the list** (decision 2). Rejected: the person would have to look for the site that they are offered to open.
- **Holding a sign-in until no window shows a site** (Web Locks, decision 3). Not chosen by the maintainer: it changes the
  last step of every sign-in on the web, and a frozen window can hold it.
- **A check of the application by the API** (BP006-D2). Not chosen by the maintainer: D2 says what the product offers, and the same
  person holds the same permission from either application.
- **The account's digest of the founding** (decision 3). Rejected: a name typed in a session that ended would come back at the next
  sign-in of the same person, against BP006-R10.

## References
- PostgreSQL 17, "Explicit Locking" (Advisory Locks) and "System Administration Functions".
- RFC 9457, "Problem Details for HTTP APIs", section 3.1.1 (`type`) and section 3.2 (extension members).
