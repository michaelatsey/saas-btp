# ADR-ARCH-074 — The operator console's passkey sign-in: an operator role claim, a server-side session cookie, the maintainer's single-use enrolment link, one script of the console's own

Status: accepted
Date: 2026-12-15
Refs: issue #285; parent #255; ADR-ARCH-042 decision 2; ADR-ARCH-050 decision 2 and Consequences;
ADR-ARCH-053 Consequences; ADR-ARCH-057 decisions 3, 5, 9, 10 and 11; ADR-ARCH-071 decision 5; BP-002
contract.md §2, §3.4, §6 and §10.

## Context
ADR-ARCH-050 decision 2 has operators sign in to a console of the identity host with an ASP.NET Core Identity
passkey, through the sign-in manager, in a cookie of the console's own (`__Host-`, `Secure`, `HttpOnly`,
`SameSite=Strict`, at most 12 hours and 30 minutes of inactivity), on accounts the maintainer creates, distinct
from persons' and holding the role operator. ADR-ARCH-057 decision 3 has the console's endpoints name that
cookie's scheme alone. Delivering it (#285) needs what no decision states: where the role is held; how the
cookie's lifetimes and its sign-out are enforced; how the maintainer creates an account and its passkey,
outside any person flow; which origin the passkeys are bound to behind the TLS proxy; and how a page rendered
as static HTML (ADR-ARCH-071) runs WebAuthn, which is a script API.

What the source states, read on 2026-12-15 in `dotnet/aspnetcore` at tag `v10.0.15`, the shared framework the
host runs (`src/Identity/Core/src/`): `SignInManager.cs` keeps a passkey ceremony's state by signing in to
`IdentityConstants.TwoFactorUserIdScheme`, and reads then signs it out at the next step; `PasskeySignInAsync`
calls the virtual `CanSignInAsync`, then signs in to the manager's `AuthenticationScheme`; `PasskeyHandler.cs`
takes the RP ID from `IdentityPasskeyOptions.ServerDomain`, else the request's host, compares the origin with the
request's `Origin` header unless `ValidateOrigin` is set, requires user verification by default, and requires the
assertion's user handle for a discoverable sign-in. The cookie handler's renewal resets the ticket's `IssuedUtc`.

## Decision
0. **Status.** Accepted in the pull request of #285; the maintainer's review before the merge is the control
   (ADR-ORG-004 §4), as for ADR-ARCH-073 decision 0.
1. **The role.** An operator account is an Identity user (`identity.accounts`) whose `UserName` is its
   identifier, as a person's is, holding the claims `role` = `operator` and `display_name` in
   `identity.account_claims`; no role table, since ADR-ARCH-042 decision 2 registers Identity without roles. It
   holds no contact and no OpenIddict authorization: the person flows reach an account through a contact only,
   so they never reach it. No migration: the tables exist since 0005.
2. **The cookies.** Two cookie schemes, each `Secure` always, `HttpOnly`, `SameSite=Strict`, path `/`, no
   domain, never persistent, so that the `__Host-` prefix holds: the session's, `Console`, cookie
   `__Host-console`; and Identity's ceremony scheme, cookie `__Host-console-passkey`, 5 minutes. The session's
   ticket is kept in the host's memory (`CookieAuthenticationOptions.SessionStore`), the cookie carrying its key
   only: a sign-out removes the ticket, so a copy of the cookie is refused afterwards. A renewal replaces only a
   ticket still held and unexpired, and keeps its sign-in instant, so a request authenticated before a sign-out
   that renews after it brings nothing back. A sign-in always stores a new ticket under a new key and removes
   the one the request's cookie names: ASP.NET Core's cookie handler, when the request presents a session that
   still resolves, renews that key instead of storing a new ticket, so that an old copy of the cookie would
   resolve to whoever signs in next on that browser and the new session would keep the old one's deadline. The
   sign-in therefore marks its request, and on a marked request the store answers that the key names no ticket
   and removes it; signing in on a browser that holds a session ends that session. The session's ticket expires
   30 minutes after its last authenticated request, being renewed at each; 12 hours after its own sign-in
   instant, which the sign-in records in the ticket, it is refused whatever the activity. The store is bounded:
   at most 10,000 tickets, its expired ones removed at most once a minute and when it is full, the check and the
   insertion made under one lock; full of unexpired tickets, it refuses one more and that sign-in answers 500,
   while every ticket it holds stays valid. Only a verified operator passkey reaches it. The ceremony's state
   is not kept in the host's memory: it stays in its own protected cookie, as Identity keeps it by default,
   deleted by the step that reads it and refused 5 minutes after it was set, so that the anonymous options
   requests store nothing on the host and no caller can fill the session's store or keep an operator from
   signing in or enrolling. A copy of a ceremony cookie is not refused within its 5 minutes, and Identity's
   handler checks the signature counter only when the authenticator keeps one, so a sign-in ceremony is made
   single use otherwise: once its assertion is verified, its challenge is recorded in the host's memory for 5
   minutes, and the same ceremony presented again is refused. Only a verified operator passkey records one, so
   no anonymous request fills that record; a restart forgets it, with the keys without which no earlier ceremony
   cookie is read. An enrolment consumes its single-use secret. A limit per client address is not set here. The Data Protection keys that
   protect both cookies are ephemeral, in memory. A restart ends every console session and ceremony. Every time
   is read on the host's `TimeProvider`.
3. **The sign-in manager.** The module registers `SignInManager<AccountUser>` as `ConsoleSignInManager`, whose
   scheme is the console's and whose `CanSignInAsync` also requires the account not locked out and the operator role, so a
   person's account is refused whatever passkey it might hold. The lockout is checked there because the
   console verifies the assertion itself under the account's lock (decision 6), so Identity's
   `PreSignInCheck`, which checks it otherwise, does not run. The console's policy (its scheme, an authenticated user, the claim
   `role` = `operator`) is named by the console's signed-in endpoints alone; the host's fallback policy stays the
   person scheme's (ADR-ARCH-057 decision 3).
4. **The relying party.** The RP ID is the host of `Messages__IdentityOrigin` and the only origin accepted is that
   origin, not the request's host or scheme: behind the TLS proxy the host does not process
   `X-Forwarded-Proto` (contract.md §10). Without the `Messages` settings, every anonymous console endpoint
   answers 500 with no body and logs a Warning naming them; no sign-in can then start, so `GET /console` and
   `POST /console/sign-out`, whose policy is checked before they run, answer 401 with no body as for any
   request without a session. Attestation is not validated (ADR-ARCH-050, Consequences).
5. **The maintainer's creation, and the enrolment.** The identity host's binary runs
   `create-operator <display name>`: it builds the host's services without serving, and, through the module's
   entry point (`IdentityModule.CreateOperatorAsync`), creates the account, its claims, and a single-use
   enrolment secret of 256 random bits, stored only as its SHA-256 with an expiry one hour later, as the Identity
   token `console` / `enrolment` (`identity.account_tokens`), in one unit of work; it writes the link
   `<IdentityOrigin>/console/enrol#<secret>` to the terminal. The secret travels in the fragment and is posted in
   a body by the page, never in a path, a query or a log, as ADR-ARCH-057 decision 10 has the stop link's. The
   maintainer runs it locally or in the running container with `docker exec`, never as a container whose output
   a platform collects. The enrolment page asks for creation options with the secret, the browser creates the
   passkey, and the page posts the secret and the credential: the host verifies the attestation with Identity's
   handler, stores the passkey and removes the secret in one unit of work. A used, expired or unknown secret is
   refused 401 with no body, the same for each. Creating accounts on staging and production stays with the
   provisioning sub-issue and the maintainer.
6. **The lock order.** The creation, the enrolment and the sign-in take the account row first (ADR-ARCH-057
   decision 5 (e)), `for update`, then its claims, tokens and passkeys; the creation inserts it first. The
   enrolment reads the secret again under that lock, so of two enrolments with one secret the second finds none;
   the sign-in locks the account its assertion's user handle names before it reads the passkey, so two sign-ins
   with one account's passkey are serialized and a replayed sign count is refused.
7. **The pages and their script.** The console's pages are Razor components rendered as static HTML in
   `SaasBtp.Identity.Pages` (ADR-ARCH-071), French first. **This amends ADR-ARCH-071 decision 5 for the console**:
   its pages load exactly one script, the console's own, a constant of the module served by the host at
   `GET /console/passkey.js`, from its own origin under `script-src 'self'`; no inline script, no Blazor script,
   no other origin. WebAuthn (`navigator.credentials.create` and `get`) is reachable from script only. Every
   console answer carries `Cache-Control: no-store`, the content security policy `default-src 'none';
   script-src 'self'; connect-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'`,
   `Referrer-Policy: no-referrer` and `nosniff`. The sign-in pages keep ADR-ARCH-071 decision 5 unchanged.
8. **The endpoints.** Unversioned, absent from the OpenAPI document (ADR-ARCH-057 decision 9). **This extends
   ADR-ARCH-057 decision 3's list of anonymous endpoints** with `GET /console/sign-in`,
   `POST /console/sign-in/options`, `POST /console/sign-in` (its passkey sign-in endpoints, already named),
   `GET /console/enrol`, `POST /console/enrol/options`, `POST /console/enrol` and `GET /console/passkey.js`. The
   console's policy protects `GET /console`, its shell, and `POST /console/sign-out`; without a valid console
   cookie they answer 401 with no body. Every post is JSON (`Content-Type: application/json`, otherwise 400), the
   sign-out included, which with `SameSite=Strict` stands for an antiforgery token.

## Consequences
- A restart of the identity host signs every operator out; an operator signs in again with the passkey.
- The identity host holds the console's session tickets in memory: one instance serves the console, as it already serves
  the sign-in pages, whose flow keys are in memory too (#318).
- The maintainer creates an operator with the host's command and opens the link on the operator's device within
  the hour; a lost or expired link is replaced by creating the account again.
- `SameSite=Strict` is scoped to the site, not the origin: a page of a sibling host of the same registrable
  domain could post to the console, which the JSON content type of every post refuses, a sign-out included.
- The other tests that sent stand-in console cookies keep them; the console's tests send the real ones to every
  person endpoint, and the sign-in pages' test of ADR-ARCH-059 decision 14 sends them too.

## Alternatives considered
- **Identity's roles.** Rejected: ADR-ARCH-042 decision 2 registers Identity without roles, and a role table
  would add a migration for one role; a claim is what the principal carries either way.
- **A stateless cookie.** Rejected: a sign-out would only delete the browser's copy, and a copied cookie would
  stay valid until its expiry.
- **A security stamp validated at each request.** Rejected: it ends every session of the operator at each
  sign-out, and reads the database at each request through the user manager outside a unit of work.
- **A page that registers a passkey for a signed-in operator only.** Rejected: an operator with no passkey cannot
  sign in, so the first passkey needs a way in that no person flow offers.
- **The ceremony's state in the host's memory, bounded.** Rejected: its options are anonymous, so any caller
  could fill a bounded store and make every operator's sign-in and enrolment fail; a store that evicts its oldest
  entry only raises the rate that does it.
- **Refusing a sign-in on a browser that holds a valid session.** Rejected: the handler would still renew the
  presented key on the next sign-in made once that session ends by its 12 hours, and an operator must be able to
  sign in again without first finding the sign-out.
- **A persisted Data Protection key ring.** Rejected: the session tickets are in memory, so a persisted key would protect
  cookies whose tickets no longer exist, and the ring would be a secret to keep at rest.

## References
- `dotnet/aspnetcore` tag `v10.0.15`, `src/Identity/Core/src/SignInManager.cs`, `PasskeyHandler.cs`,
  `IdentityPasskeyOptions.cs`, `IdentityServiceCollectionExtensions.cs`, and
  `src/Security/Authentication/Cookies/src/CookieAuthenticationHandler.cs` and `src/Http/Authentication.Abstractions/src/ITicketStore.cs`, read 2026-12-15.
- Microsoft Learn, "Enable passkeys" (aspnetcore-10.0), as ADR-ARCH-050 reads it.
- W3C Web Authentication Level 3, `PublicKeyCredential.parseCreationOptionsFromJSON`,
  `parseRequestOptionsFromJSON` and `toJSON()`.
