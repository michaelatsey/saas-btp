# ADR-ARCH-072 — A redeemed refresh token kept until it expires, so that its reuse ends its session for the session's whole 30 days

Status: accepted
Date: 2026-12-14
Refs: issue #417; parent #255; #273 and its pull request #419; #357 and its pull request #424;
ADR-ARCH-044 decisions 1, 3, 4 and 7; ADR-ARCH-053 decision 6; ADR-ARCH-057 decision 5; ADR-ARCH-061
decisions 2, 3, 4, 6 and 8.

## Context
A session lasts 30 days from its sign-in (ADR-ARCH-044 decision 4), and a refresh token reused beyond
the 30-second leeway ends it (decision 3). The scheduler prunes OpenIddict's entries older than 14 days,
measured on their creation date. The two decisions that set what it prunes diverge: ADR-ARCH-044 decision 7
prunes "Revoked and expired tokens and authorizations"; ADR-ARCH-053 decision 6 prunes those "that are
revoked, redeemed or expired". ADR-ARCH-061 decision 3 (its Pruning bullet) partly supersedes both for the
statement, and keeps OpenIddict's selection, which is ADR-ARCH-053 decision 6's.

So a refresh token redeemed and older than 14 days is deleted while its session can still be refreshed.
OpenIddict 7.9.0 reads a presented refresh token as follows (`src/OpenIddict.Server/OpenIddictServerHandlers.Protection.cs`,
the validation handlers in the order of `DefaultHandlers`, lines 26 to 44):

- `RestoreTokenEntryProperties` (line 756) looks the entry up. With none, the token is refused
  `invalid_token` (ID2003, lines 803 to 826), and nothing is revoked. With one, the token's creation and
  expiration dates are restored from it (lines 858 to 862).
- `ValidateExpirationDate` (line 951) refuses an expired token, with a clock skew of zero
  (`OpenIddictServerOptions.cs` line 197), and revokes nothing.
- `ValidateTokenEntry` (line 1212): a redeemed refresh token within `RefreshTokenReuseLeeway` of its
  redemption date is accepted (`IsReusableAsync`, lines 1363 to 1380); beyond it,
  `RevokeByAuthorizationIdAsync` runs (line 1260), which the host's token store records, so that the
  session ends (ADR-ARCH-061 decision 8).

Once its entry is pruned, a reused refresh token therefore ends nothing, and a client that presents its
token again within the leeway is refused and signs the person out (#419, "Known gaps").

A refresh token's expiration date is its session's deadline. `SessionDeadline` sets the first one's
expiry to the authorization's creation date plus the refresh token lifetime, 30 days, with
`DisableSlidingRefreshTokenExpiration` (`OpenIddictServer.cs` lines 104 to 106). OpenIddict 7.9.0's
`PrepareRefreshTokenPrincipal` copies the redeemed token's expiry to the next one when sliding expiration
is disabled (`OpenIddictServerHandlers.cs` lines 4473 to 4485). `CreateTokenEntry` stores the principal's
creation and expiration dates in the entry (`OpenIddictServerHandlers.Protection.cs` lines 1537 and 1538).
OpenIddict stores a refresh token under the type `urn:ietf:params:oauth:token-type:refresh_token`
(`TokenTypeIdentifiers.RefreshToken`, `src/OpenIddict.Abstractions/OpenIddictConstants.cs` line 634).

## Decision
0. **Status.** Accepted in the pull request of #417; the maintainer's review before the merge is the
   control (ADR-ORG-004 §4), as for ADR-ARCH-061 decision 0.
1. **A redeemed refresh token is kept until it expires.** A token of type
   `TokenTypeIdentifiers.RefreshToken`, of status `redeemed`, that has an expiration date is not pruned
   for being redeemed. Once older than 14 days, measured on its creation date as before, it is pruned when
   it has expired, or its authorization is no longer valid. Its expiry is its session's deadline, so it is
   kept exactly while the session can be refreshed. Until then, its reuse beyond the leeway ends the
   session (ADR-ARCH-044 decision 3), and its reuse within the leeway is answered.
2. **The selection in force, and which decision holds.** The token prune selects OpenIddict 7.9.0's rows
   (`OpenIddictEntityFrameworkCoreTokenStore.cs` lines 610 to 613), which are ADR-ARCH-053 decision 6's,
   with ADR-ARCH-061 decisions 3 and 4's statement, less decision 1's exclusion. That selection is:
   - a token created more than 14 days ago;
   - whose status is neither `valid` nor `inactive`, a redeemed refresh token with an expiration date
     excepted;
   - or whose authorization is not valid;
   - or that has expired.

   ADR-ARCH-044 decision 7's "Revoked and expired" is completed by ADR-ARCH-053 decision 6. That decision
   prunes redeemed entries, and so does OpenIddict's selection, which also prunes the tokens of an
   authorization that is not valid and those of any other status. ADR-ARCH-053 decision 6's "redeemed" is
   superseded for refresh tokens with an expiration date. It still applies to every other redeemed token,
   that is, to authorization codes.

   ADR-ARCH-061 decision 3's "OpenIddict's selection is kept" is partly superseded for the token prune:
   that prune's selection is OpenIddict 7.9.0's with this one exclusion. ADR-ARCH-061's rejected
   alternative, "a pruning of our own", is not reopened: the managers' `PruneAsync` stay the entry point,
   and only the status branch of the token selection differs. The authorization prune's selection is
   unchanged and is still OpenIddict's.
3. **Unchanged.** Authorization codes: a redeemed one is still pruned by its status after 14 days. Also
   unchanged: access tokens, every other status, the 14 days, the creation-date measure, and the
   authorization prune. An authorization goes once it is not valid or is ad-hoc, and none of its tokens is
   left. So a session's authorization stays while its kept refresh tokens do, and goes in the run that
   deletes its last token, the authorization prune following the token prune in one unit of work
   (ADR-ARCH-061 decision 4), or at a later run.
4. **No expiration date, no exception.** A redeemed refresh token with no expiration date is pruned by its
   status, as before, so that nothing is kept without bound. None is issued: `SessionDeadline` always sets
   one.
5. **When a session's rows become eligible.** Two conditions, read separately, make a token of a session
   eligible for the prune:
   - its expiry: the session's deadline, 30 days after the sign-in;
   - its age: its creation more than 14 days ago.

   Once a session can no longer be refreshed, each of its tokens is eligible when its own 14 days have also
   passed. The last is eligible at about 44 days after the sign-in at the latest, and the authorization in
   the run that deletes its last token, or at a later run. Deletion itself depends on a run that reaches and locks
   the row: a row another transaction holds is skipped, and a phase stops at its bound, until a later run
   (ADR-ARCH-061 decisions 4 and 6). A refresh token presented after its expiry is refused as expired and
   ends nothing; its session can no longer be refreshed either, so there is nothing left to end.
6. **Lock order and unit of work unchanged** (ADR-ARCH-061 decisions 4 and 6). Only the selection's
   predicate changes. These stay as they are:
   - the locking statement, `order by t.id limit n for update of t skip locked`;
   - the batches and their bound;
   - tokens then authorizations, in one unit of work, the lock timeout set first.

   The expiry is compared with the database's `now()`, as the statement already does.
7. **An OpenIddict upgrade** compares the token prune's selection with the new version's (ADR-ARCH-061,
   Consequences), decision 1's exclusion recorded as deliberate. The test that each override changes the
   same rows as OpenIddict's statement states the exclusion and expects exactly OpenIddict's rows less it,
   on tokens of both types OpenIddict redeems.

## Consequences
- A redeemed refresh token reused at any time before its session's 30 days ends the session, and one
  presented again within the leeway is answered, whenever the scheduler ran.
- A session keeps one redeemed refresh token per refresh over up to 30 days, instead of up to 14. With
  access tokens of 10 minutes (ADR-ARCH-044 decision 1), an active client refreshes up to about six times
  an hour, so an active session holds up to about 30 days of such rows instead of about 14. Ending the
  session locks and revokes them, with its other tokens, in its one ascending statement (ADR-ARCH-061
  decisions 2 and 3). This is a larger lock set per ending, bounded by the session's life.
- A redeemed refresh token stays in the store up to about 30 days longer than before. It holds what
  OpenIddict already stored for it; no column is added and no script is needed.
- `contract.md` (BP-002) and the index record what this ADR changes in ADR-ARCH-044, ADR-ARCH-053 and
  ADR-ARCH-061.

## Alternatives considered
- **Keeping every redeemed token until it expires.** Rejected: it would change the pruning of
  authorization codes, which a reuse within their 5 minutes already covers (ADR-ARCH-061 decision 7) and
  which #417 leaves out of its scope.
- **Measuring the age from the redemption date.** Rejected: 14 days after the last redemption is still
  shorter than the session.
- **Raising the age to 30 days for every entry.** Rejected: it keeps revoked and expired entries longer
  than they are needed.
- **A table of redeemed token identifiers of our own.** Rejected: OpenIddict reads the entry itself
  (`RestoreTokenEntryProperties`), so a side table cannot make a reuse end its session without replacing
  OpenIddict's handlers.
- **Pruning an expired redeemed refresh token at once, rather than at 14 days.** Rejected: it changes the
  age of expired entries, which ADR-ARCH-044 decision 7 sets, for rows nothing reads once expired.

## References
Read on 2026-12-14:
- OpenIddict, tag 7.9.0, commit 31893c74ca8d216a380de954171a3795f955dc96:
  - `src/OpenIddict.Server/OpenIddictServerHandlers.Protection.cs` (`DefaultHandlers`,
    `RestoreTokenEntryProperties`, `ValidateExpirationDate`, `ValidateTokenEntry`, `CreateTokenEntry`);
  - `src/OpenIddict.Server/OpenIddictServerHandlers.cs` (`PrepareRefreshTokenPrincipal`);
  - `src/OpenIddict.Server/OpenIddictServerOptions.cs` (`ClockSkew`, `RefreshTokenLifetime`,
    `RefreshTokenReuseLeeway`);
  - `src/OpenIddict.EntityFrameworkCore/Stores/OpenIddictEntityFrameworkCoreTokenStore.cs` (`PruneAsync`);
  - `src/OpenIddict.Abstractions/OpenIddictConstants.cs` (`TokenTypeIdentifiers`).
- Repository: `apps/api/src/modules/Identity/SaasBtp.Identity.Adapters/Persistence/OpenIddictStores/IdentityTokenStore.cs`;
  `apps/api/src/modules/Identity/SaasBtp.Identity.Adapters/Scheduling/OpenIddictPruning.cs`;
  `apps/api/src/modules/Identity/SaasBtp.Identity.Adapters/SignIn/SessionDeadline.cs`;
  `apps/api/src/hosts/SaasBtp.Identity/Server/OpenIddictServer.cs`.
