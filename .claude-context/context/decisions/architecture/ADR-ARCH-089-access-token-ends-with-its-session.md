# ADR-ARCH-089 — An access token never outlives its session's 30 days: the identity host bounds its expiry

Status: accepted
Date: 2026-12-27
Refs: issue #293, parent #255; #274 (the delivery that found the question); BP-002 contract.md section 3.1.
Extends: ADR-ARCH-044 decisions 1 and 4, ADR-ARCH-043 decision 2, ADR-ARCH-083 (the sync token's lifetime).
Supersedes: none.

## Context
A session lasts 30 days from its sign-in, absolute (ADR-ARCH-044 decision 4). Its refresh tokens expire then. Its
access tokens have a lifetime of their own, 10 minutes (decision 1), or 9 for the sync audience (ADR-ARCH-083): one
obtained by a refresh in the session's last minutes would state an expiry after the session's end.

`identity.session_is_active` (ADR-ARCH-053 decision 5) reads whether the authorization is valid and whose it is. It
does not count the 30 days, and nothing revokes an authorization at the instant they pass. The identity host counts
them itself at each request to its own endpoints. The delivery of #274 found that the API, which only calls the
function, would not, and #293 asks for one of two answers: the function counts them, or the token never outlives them.

The maintainer chose the second on 2026-12-27, in #293's Context, and asked for no design by the two models
(ADR-ORG-017 section 1): both answers were named there, the limit is already decided, and this one is easy to undo.

## Decision
1. **The identity host bounds every access token by its session's end.** At the token endpoint, for the code
   exchange and for every refresh, whatever the audience, an access token whose expiry would be later than the one of
   the session's refresh token takes that one: 30 days after the sign-in.
2. **It only shortens.** A lifetime that ends sooner stays as it is: 10 minutes, or 9 for the sync audience.
3. **The API counts nothing.** Its check of `exp`, with the 30-second skew of ADR-ARCH-038 decision 1, refuses the
   token once the session's 30 days have passed. `identity.session_is_active` is unchanged, and keeps the one question
   it answers: whether the session was ended.

## Consequences
- From 30 days and 30 seconds after the sign-in, no access token of the session is accepted by the API, although the
  function may still answer that the authorization is valid. The 30 seconds are the skew every expiry has.
- The same bound holds for PowerSync, which validates the sync token without reading the session.
- `expires_in` is smaller than 600 in the last 10 minutes of a session, and can be 0 or absent at its last instant. A
  client then has a token of no use, and its next refresh is refused `invalid_grant`: the person signs in again, as
  ADR-ARCH-044 decision 4 decides.
- A token issued before this decision is deployed keeps the expiry it states, for 10 minutes at most.
- The rule is one handler of the identity host, `SessionDeadline`, beside the one that sets the refresh token's expiry.

## Alternatives considered
- **`identity.session_is_active` counts the 30 days.** Rejected: the session's lifetime would be written twice, in the
  host's settings and in a function changed by a migration, and the two could differ. The sync token would not be
  bounded, since PowerSync never calls the function.
- **The API reads the sign-in's instant.** Rejected: the function is the only object of `identity` the API uses
  (ADR-ARCH-053 decision 5).
- **The scheduler revokes a session at its 30 days.** Rejected: it runs every minute at best, and a stopped scheduler
  would extend every session.

## References
- OpenIddict 7.9.0, sources read on 2026-12-26: `src/OpenIddict.Server/OpenIddictServerHandlers.cs`
  (`PrepareAccessTokenPrincipal`, `PrepareRefreshTokenPrincipal`, `GenerateAccessToken`, the `expires_in` parameter),
  https://github.com/openiddict/openiddict-core/tree/7.9.0.
- `apps/api/src/modules/Identity/SaasBtp.Identity.Adapters/SignIn/SessionDeadline.cs`.
