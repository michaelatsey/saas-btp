# ADR-ARCH-073 — The creation flow on the sign-in pages: a creation authorization that holds no token, closed by the redirect

Status: accepted
Date: 2026-12-14
Refs: issue #319; parent #255; #318 (the sign-in pages); #276 (adding a contact while signed in);
ADR-ARCH-044 decisions 2 and 7; ADR-ARCH-053 decision 6; ADR-ARCH-055 decisions 1, 4, 5 and 7;
ADR-ARCH-057 decisions 3, 4 and 5; ADR-ARCH-059 decisions 4, 8 and 13; ADR-ARCH-061 decision 4;
ADR-ARCH-071; BP-002 contract.md §3.1, §3.2, §7 and §8.

## Context
ADR-ARCH-059 decision 4 has the sign-in pages, after a creation and before the redirect, offer a
second contact, show the phone-only notice and BP002-R6's warning, and prove that contact with its
code (contract.md §3.1 "The creation flow", §8; BP002-AC-01 to BP002-AC-03); it leaves to #319 how the
pages reach the addition. #276's handlers (`RequestContactCodeHandler`, `AddContactHandler`, on
`SignedInHandler`) need a signed-in person: an account and a session, an OpenIddict authorization they
hold `for share` as their last lock (ADR-ARCH-057 decision 4). The pages hold no token before the
redirect, and keep no state (#318): each step is bound to the authorization request by the flow value,
an HMAC over its parameters, under a key the host keeps in memory.

Signing the person in to OpenIddict at the creation, as a sign-in does, would issue the authorization
code in the creation's request; the addition would then come after the redirect, which decision 4
excludes.

## Decision
0. **Status.** Accepted in the pull request of #319; the maintainer's review before the merge is the
   control (ADR-ORG-004 §4), as for ADR-ARCH-061 decision 0.
1. **A creation authorization.** A confirmed creation creates, in the authorization request's unit of
   work, an ad-hoc authorization as a sign-in does (subject, client, scopes, the `contact` property), and
   signs nothing in to OpenIddict: no authorization code, no token. That authorization is the session
   #276's handlers hold while the pages offer the second contact. It never holds a token, so no host
   accepts anything of it. Ending the account's other sessions revokes it with them, as every valid
   authorization of the account (`SessionStore.EndOthersAsync`); a list or a count of the account's
   sessions, which none of today's endpoints gives, leaves out an authorization that holds no token. A
   sign-in to an existing account is unchanged.
2. **The `created` value.** The pages carry the person in a field of their own, `created`: the account,
   the creation authorization, the creation's instant and, once its code was sent, the second contact.
   It is encrypted and authenticated with AES-GCM under the host's in-memory ticket key, a purpose label
   of its own, the flow value as associated data. An altered value, a value of another authorization
   request, or a request whose parameters changed reads as nothing, and the page answers "no longer
   valid": #276's handlers are reached only for the account this value carries. The field is removed
   from the request before OpenIddict logs it, and never enters the flow value.
3. **#276's handlers, unchanged.** A Features port, `ICreationContacts`, implemented in the Adapters,
   opens a DI scope per call and builds the handler with `ActivatorUtilities`, giving it a caller that
   returns that person. There is no second `ICaller` registration: the container's stays the token's
   caller. Each handler runs in its own scope's unit of work, committed on its own: the second contact's
   code request is verified under Turnstile's `new_contact_code` action with the browser's address, takes
   a per-IP permit and counts in the route's daily ceiling, as the signed-in request does (ADR-ARCH-055
   decisions 1, 4, 5 and 7; ADR-ARCH-059 decision 8 does not apply, the pages being the identity host's
   own). That request proves a new contact only: #276's recording is given an option that refuses, as a
   failed check and rolled back before any permit, a contact the account holds when the recording reads it
   (`ISignedInCodeStore.RecordAsync`, `newContactOnly`), so that a contact the account came to hold since the
   check, by a concurrent addition or one whose redirect failed, is never sent a code without Turnstile; the
   signed-in request is unchanged. The addition sends the « Contact added » notice after its commit
   (BP002-R15); an addition step sent again once the account holds its contact (its redirect failed) is not
   run again, and ends the flow. The pages answer every outcome with contract.md §7's texts, and a contact
   another account holds with its row "Contact held by another account".
4. **The redirect closes the flow.** « Plus tard », or an addition that leaves the contact held, ends the
   flow in the authorization request's unit of work: the account's row (e) `for share`, as a sign-in
   holds it, then the creation authorization (g) `for update`; only when it is valid, the account's, the
   request's client's and less than 30 minutes old, it is revoked, and the session's authorization is
   created as a sign-in creates it, a new row with the same `contact` property, and its principal, the
   same as a sign-in's, signed in to OpenIddict, which inserts the authorization code (f), a new row.
   Otherwise the page answers "no longer valid". The new rows are the exception ADR-ARCH-059 decision 4
   already makes to ADR-ARCH-057 decision 5's order for a sign-in. Nothing in the token response, the
   access token or the session tells the client that the account was created.
5. **After the redirect.** Every step of the flow first reads, without a lock, whether its creation
   authorization is still valid; this read stands in, before the handler runs, for ADR-ARCH-057 decision
   4's per-request check of the session, which the handler makes again under its lock. Revoked, the page
   answers "no longer valid", and nothing is called, sent, counted or written. A step that races the
   redirect reaches the handler, whose last lock reads the session (g) `for share`: after the redirect's
   commit, it finds the session ended, writes and counts nothing, and the page answers "no longer
   valid"; holding the row first, it commits before the redirect, which waits for it. A code request
   committed before the redirect may be delivered after it. A redirect replayed or racing another waits
   on (g) `for update` and finds it revoked: one authorization code per creation.
6. **Bounds.** The steps after a creation are accepted for 30 minutes from the creation's instant
   (`SignInFlow.Lifetime`), read from `created`, whatever the authorization request's own 30 minutes, and
   checked again at the redirect from the creation authorization's creation date. The second contact's
   code keeps its own 10 minutes and lock (contract.md §3.2). The account's own contact entered as the
   second contact needs no proof: nothing is requested, and the flow ends as for a contact already held.
7. **An abandoned creation.** The account exists; its creation authorization stays valid with no token
   until OpenIddict's prune deletes it, 14 days after its creation (ADR-ARCH-053 decision 6, ADR-ARCH-061
   decision 4). The scheduler's revocation of authorizations whose code expired unredeemed is unchanged.
   The person signs in again from the application, to the account created.

## Consequences
- ADR-ARCH-044's "one OpenIddict authorization per sign-in" holds for the session; a creation adds one
  authorization that is never a session, revoked at the redirect or left to the prune.
- ADR-ARCH-057 decision 4's check of the session before a handler runs is made, for these steps, by the
  pages' read of decision 5, since the request carries no access token.
- The pages hold one more field, `created`, and keep no more state than before: a restart of the host
  refuses the creation flows in progress; their accounts exist, and their people sign in again.
- No schema change.

## Alternatives considered
- **Signing in at the creation and adding the contact after the redirect, in the application.** Excluded
  by ADR-ARCH-059 decision 4 and contract.md §8: the pages offer it before the redirect.
- **A second `ICaller` registration for the pages.** Two registrations, one winning by order, which the
  repository rules exclude; a fixed caller given to the handler's constructor reaches the same handler
  without one.
- **Revoking an unfinished creation authorization in the scheduler's job.** It would change the job
  contract.md §3.1 and §5 describe, which #319 does not open; the bound of decision 6 and the prune of
  decision 7 suffice, the authorization holding no token.
- **Using the authorization request's own 30 minutes as the bound.** A creation made late in the request
  would leave its person no time to add a contact.

## References
- `apps/api/src/modules/Identity/SaasBtp.Identity.Adapters/SignIn/AuthorizationSignIn.cs`
- `apps/api/src/modules/Identity/SaasBtp.Identity.Adapters/SignIn/Pages/CreationContacts.cs`
- `apps/api/src/modules/Identity/SaasBtp.Identity.Adapters/SignIn/Pages/SignInFlowProtection.cs`
- `apps/api/src/modules/Identity/SaasBtp.Identity.Features/SignIn/Pages/SignInPagesHandler.cs`
- `apps/api/tests/SaasBtp.Identity.IntegrationTests/SignInPagesCreationFlowTests.cs`
