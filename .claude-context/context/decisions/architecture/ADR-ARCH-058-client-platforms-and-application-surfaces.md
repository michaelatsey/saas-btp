# ADR-ARCH-058 — The product's application surfaces and client platforms: a marketing site, one web application behind a BFF, an Android field application on Expo and PowerSync, one sign-in UI on the identity host through the authorization code flow with PKCE

Status: accepted
Date: 2026-11-28
Refs: issue #295; parent #255 (BP-002); BP-002 `process.md` (TSK-1, TSK-2, TSK-10, TSK-11,
BP002-R6, BP002-D2, BP002-D4), `acceptance.md`, `contract.md` §3, §7 to §10; `architecture.md` §5,
§6, §8; ADR-ARCH-018; ADR-ARCH-025; ADR-ARCH-042; ADR-ARCH-043; ADR-ARCH-044; ADR-ARCH-048;
ADR-ARCH-050; ADR-ARCH-051; ADR-ARCH-055; ADR-ARCH-057; ADR-ORG-004.

## Context
The platform of the field client is open (`architecture.md` §8: "Increment-1 field client platform
(PWA vs Expo)"), and gates whether increment 1 ships on web or mobile. BP-002's contract leaves to
that decision the client parts of twelve scenarios (§8, "Not covered until the client platform is
decided"), and ADR-ARCH-051 decision 4 leaves to it the per-person protection of captures at rest.
ADR-ARCH-055 decision 1 asks the client platform's decision to verify the Turnstile widget on the
field devices before relying on it; ADR-ARCH-048's table leaves the factor's input to the client
platform. The identity service registers one client, `saasbtp-field`, public, signing in through a
custom grant that exchanges a contact and its code for tokens (ADR-ARCH-042 decision 2,
ADR-ARCH-057 decision 2); no client exists for a web application. `apps/web/`, `apps/mobile/` and
`packages/` hold only a `.gitkeep`.

The maintainer's directions of 2026-11-28:
- In issue #295: "the product has a marketing site, one web application for client companies and
  their members, the platform operator's back-office, and an Android application for the field; each
  feature is delivered complete, through its screens."
- In the /fix-issue 295 session, choosing among three sign-in designs: "authorization code + PKCE
  for both clients, one sign-in UI on the identity host"; for the web, "a BFF on the Next.js server, a
  confidential client (RFC 10017 §6.1.3.1, §6.1.4.3)"; for Android, "a public client using the system
  browser (Custom Tabs), never a WebView (RFC 8252 §8.12)"; "The custom contact-code grant is
  superseded: cite RFC 10017 §7.3 and RFC 9700 §2.4"; ADR-ARCH-042 decision 2's sign-in exchange row
  and ADR-ARCH-057 decision 2's field-client permissions superseded; ADR-ARCH-055 decision 1's
  field-client widget amended.
- At the plan review's cap (ADR-ORG-004 §2), on the same day: the BFF "obtains its saasbtp-identity
  token by a refresh with scope=identity (ADR-ARCH-057 decision 2), one refresh at a time on the
  session's single chain"; "decide no topology in this ADR, and drop the amendment of ADR-ARCH-055
  decision 7. Record a named open part instead"; "The creation question, the second contact offered,
  the phone-only notice and the BP-R6 warning (BP002-AC-01 to AC-03, AC-05) are on the identity
  host's sign-in pages, in the same flow, before the redirect back to the client. No token-response
  field."

What the sources state, read on 2026-11-28. [DOC] marks a fact of an official documentation page or
standard, [SRC] a fact read in OpenIddict's source at tag 7.9.0, which shows behaviour, not a
documented commitment (as in ADR-ARCH-042 and ADR-ARCH-057). Each page is listed under References.

The standards:
- [DOC] BCP 212 "contains 2 RFCs": RFC 10017 (OAuth 2.0 for Browser-Based Applications, August
  2026) and RFC 8252 (OAuth 2.0 for Native Apps).
- [DOC] RFC 10017 §7.3: "The Resource Owner Password Credentials Grant MUST NOT be used, as described
  in Section 2.4 of [RFC9700]"; "browser-based applications using OAuth or OpenID Connect MUST use a
  redirect-based flow (e.g., the OAuth Authorization Code grant type)". §6: the patterns "are
  presented in decreasing order of security". §6.1.4.3, the BFF: "strongly recommended for business
  applications, sensitive applications, and applications that handle personal data". §6.3.4.3, a
  browser-based OAuth client: "not recommended" for them; §6.2.4.4, a token-mediating backend: "it
  is strongly recommended to evaluate if adopting a full BFF ... is a viable alternative".
- [DOC] RFC 10017, the BFF: "the BFF MUST act as a confidential client" (§6.1.3.1); "Since tokens are
  only available to the BFF, there are no tokens available to extract from the browser" (§6.1);
  "Server-side sessions expose only a session identifier and keep all data on the server"
  (§6.1.2.3); its cookies "MUST" be `Secure` and `HttpOnly`, "SHOULD" be `SameSite=Strict`, and
  "SHOULD" carry a prefix such as `__Host-Http-` (§6.1.3.2); "The BFF MUST implement a proper CSRF
  defense" (§6.1.3.3), and "SHOULD require that the browser-based application includes a custom
  request header" (§6.1.3.3.2); "the BFF MUST enforce strict outbound request controls by validating
  destination hosts", with "an explicit allowlist of approved resource servers" (§6.1.3.6).
- [DOC] RFC 9700 §2.4: "The resource owner password credentials grant [RFC6749] MUST NOT be used";
  it "insecurely exposes the credentials of the resource owner to the client", increases the attack
  surface "Even if the client is benign", and trains users "to enter their credentials in places
  other than the authorization server". §2.1.1: "Public clients MUST use PKCE"; "For confidential
  clients, the use of PKCE [RFC7636] is RECOMMENDED"; "Authorization servers MUST support PKCE".
  §2.2.2: "Refresh tokens for public clients MUST be sender-constrained or use refresh token rotation".
- [DOC] RFC 8252: "native apps MUST use an external user-agent to perform OAuth authorization
  requests" (§5); the browser is "the RECOMMENDED external user-agent", in-app browser tabs
  "RECOMMENDED, for usability reasons" (§6); "Public native app clients MUST implement the Proof Key
  for Code Exchange" (§6); claimed "https" redirect URIs: "native apps SHOULD use them over the other
  options where possible" (§7.2); a private-use scheme "MUST use a URI scheme based on a domain name
  under their control" (§7.1); native apps "MUST be registered with the authorization server as"
  public clients (§8.4); "it is NOT RECOMMENDED for authorization servers to require client
  authentication of public native apps clients using a shared secret" (§8.5); "native apps MUST NOT
  use embedded user-agents to perform authorization requests", which "are unsafe for use by third
  parties to the authorization server by definition" (§8.12); on Android, "the Android Custom Tab
  feature, which implements the in-app browser tab pattern" (Appendix B.2).

OpenIddict:
- [DOC] "Choosing the right flow": the authorization code flow is "the recommended flow for any
  scenario involving end users, whether they log in using a password, a PIN, a smart card or even an
  external provider"; "If the client application is a confidential application ... authentication is
  required"; the password flow is "not recommended for new applications".
- [DOC] Introduction: OpenIddict "leaves user authentication up to the implementer"; with
  pass-through, "the OpenIddict server allows handling authorization, logout and token requests in
  custom controller actions or any other middleware", and "OpenIddict will always validate incoming
  requests first"; the sample enables `EnableAuthorizationEndpointPassthrough()` and answers with
  `Results.SignIn(..., OpenIddictServerAspNetCoreDefaults.AuthenticationScheme)`.
- [DOC] "Proof Key for Code Exchange": enforced "globally by calling
  `options.RequireProofKeyForCodeExchange()`" or "per-client" with
  `Requirements.Features.ProofKeyForCodeExchange`; its sample client holds
  `Permissions.Endpoints.Authorization`, `Permissions.Endpoints.Token`,
  `Permissions.GrantTypes.AuthorizationCode`, `Permissions.GrantTypes.RefreshToken`,
  `Permissions.ResponseTypes.Code` and `RedirectUris`. Whether `plain` is accepted is not stated.
- [DOC] "Application permissions": "if the permission corresponding to a specific feature has not been
  granted, the OpenIddict server automatically rejects the request"; scope permissions use
  `Permissions.Prefixes.Scope`; "The openid and offline_access scopes are special-cased by OpenIddict
  and don't require explicit permissions".
- [DOC] "Assertion-based client authentication": `private_key_jwt` "is more secure than traditional
  client secrets and now benefits from a broad support in client libraries, it is the recommended
  option for most scenarios"; "Ideally, client secrets should only be used for backwards
  compatibility"; the key "must be attached to the `JsonWebKeySet` of the client application via
  `IOpenIddictApplicationManager`".
- [DOC] "Pushed Authorization Requests": "fully supported ... in OpenIddict 6.1.0 and higher", enabled
  with `SetPushedAuthorizationEndpointUris`, a client "must be explicitly granted the pushed
  authorization endpoint permission"; the lifetime of a `request_uri` and whether it may be used more
  than once are not stated. No page read states whether the authorization endpoint accepts a POST.
- [SRC] `OpenIddictServerHandlers.cs`, `AttachAuthorization`: creates "an ad-hoc authorization, if
  necessary", when a sign-in returns an authorization code, a device code or a refresh token, except
  "If an authorization identifier was explicitly specified"; it attaches the identifier to the
  principal "so that it is attached to all the derived tokens, allowing batched revocations support".
  `PrepareAuthorizationCodePrincipal`: "Other claims are always included in the authorization code,
  even private claims". `RedeemTokenEntry`: a token other than a refresh token is marked redeemed "to
  prevent future reuses", and a second redemption is rejected.
- [SRC] `OpenIddictServerOptions.cs`: authorization codes "remain valid after being issued" 5 minutes
  by default.

The field platform:
- [DOC] React Native, "Set Up Your Environment": "if you're building a new app with React Native, we recommend using a
  Framework"; "most developers benefit from using a React Native Framework like Expo". The
  documentation's current version is 0.88.
- [DOC] Expo, "Reference" (SDK versions): SDK 58.0.0 depends on React Native 0.88 and React 19.3.0;
  it supports Android "7+", compileSdkVersion 37, targetSdkVersion 36. Expo, "Introduction to
  development builds": a development build "is essentially your own version of
  Expo Go where you are free to use any native libraries", and "is recommended when you want to create
  your own app and release to app stores". Expo, "Expo Build", "Local app compilation" and "Submit
  to app stores": a hosted build service, local builds (`eas build --local`, `npx expo run:android`)
  and Expo Submit, which "uploads your .aab to Google Play Console
  and places it in the track you choose (internal, alpha, beta, or production)".
- [DOC] Expo, "WebBrowser" (`expo-web-browser`): "On Android, it uses `ChromeCustomTabs`"; `openAuthSessionAsync`
  is "done using a "custom Chrome tabs" browser, AppState, and Linking APIs". Expo, "AuthSession":
  `usePKCE` "Default: `true`", `codeChallengeMethod` "Default: `CodeChallengeMethod.S256`", "You should
  never use `Plain`", `ResponseType.Code` by default; the redirect of a production build must be
  defined, "because it cannot be inferred automatically". Expo, "Android App Links": `intentFilters`
  with `autoVerify` "required for Android App Links to work correctly", and
  `/.well-known/assetlinks.json` served "over an HTTPS connection" with `package_name` and
  `sha256_cert_fingerprints`.
- [DOC] Expo, "SecureStore" (`expo-secure-store`): "On Android, values are stored in SharedPreferences, encrypted with
  Android's Keystore system"; "Data saved using expo-secure-store will not be preserved upon app
  uninstallation"; without a custom backup configuration, it "will automatically configure the Auto
  Backup system to ignore the expo-secure-store data" (`configureAndroidBackup`, default true).
  Expo, "Authentication": for Android apps, the session can be stored "securely using
  expo-secure-store".
- [DOC] Android, "Overview of Android Custom Tabs": Custom Tabs "are powered directly by the user's preferred browser and automatically
  share the state and features offered by it", while WebViews "don't share state with the browser".
  Android, "Handling Android App Links": "deep links to your website can immediately open corresponding content in your app,
  without requiring the user to select your app"; "App Links is supported on Android 6 and later, on
  devices that have Google services". Android, "Android Keystore system": "Key material never enters the application process";
  it lets "an individual app store its own credentials, which only that app can access". Android
  Open Source Project, "Application sandbox": "Android assigns a unique user ID (UID) to each Android app and runs it in its own
  process"; "By default, apps can't interact with each other". Android, "Sign your app": an update
  is allowed "if
  the certificates match"; "If you sign the new version with a different certificate, you must
  assign a different package name to the app". Android, "Access app-specific files": for internal
  storage, "The system prevents other apps from accessing these locations", "Other apps cannot
  access files stored within internal storage", and "on Android 10 (API level 29) and higher, these
  locations are encrypted"; "When the user uninstalls your app, the files saved in app-specific
  storage are removed". The page names neither databases nor SharedPreferences. No page read states the limits of these protections
  on a rooted device.

PowerSync:
- [DOC] PowerSync, "React Native & Expo SDK": installed with `@powersync/react-native` and
  `@op-engineering/op-sqlite`, "the SQLite library used by the PowerSync SDK on React Native"; it
  "currently supports version 1.17.0 or later of @op-engineering/op-sqlite"; "Our native database
  adapter is not compatible with Expo Go's sandbox environment"; PowerSync, "Expo Go Support": the
  native adapter is "suitable for both development builds and production deployment"; PowerSync,
  "Supported Platforms": React Native 0.72, Expo 49, Android "SDK 24 (Android 7.0)".
- [DOC] PowerSync, "Data Encryption": "The React Native SDK uses OP-SQLite, which supports encryption through
  SQLCipher"; the key's option is given in the README of `@powersync/react-native`, not read.
- [DOC] PowerSync, "Client-Side Integration": `fetchCredentials` "typically returns an object with token (JWT) and endpoint
  fields"; "The client SDK places every local write in an upload queue and calls this function
  [`uploadData`] to upload the queued mutations to your write endpoint"; PowerSync, "Setup Guide":
  "Client writes are committed locally first, then enter an upload queue and are sent to your
  application backend for validation and persistence". "Client-Side Integration": "When the token has 30 seconds or less remaining, the SDK pre-fetches new
  credentials in the background"; "If the token expires ..., the SDK invalidates cached credentials
  and calls fetchCredentials() again when reconnecting"; "If the PowerSync Service responds with a
  401 status, credentials are invalidated". Whether the service closes an open stream at expiry is
  not stated.
- [DOC] PowerSync, "Custom Authentication": ES256 accepted ("ES256, ES384 or ES512 for ECDSA"); "A kid must be
  specified and must match the kid in the JWT"; "The aud of the JWT must match the PowerSync instance
  URL (for Cloud) or one of the audiences configured in client_auth.audience (for self-hosted)"; "The
  user ID must be used as the sub of the JWT", read in the sync configuration as `auth.user_id()`
  (PowerSync, "Parameters" of sync streams);
  "The JWT must expire in 24 hours or less, and 60 minutes or less is recommended", and also "JWTs
  older than 60 minutes are not accepted by PowerSync", both on that page, which does not reconcile
  them. Self-hosted, `client_auth` takes a `jwks_uri` and an `audience` list. PowerSync, "Setup
  Guide": PowerSync is "available as a cloud-hosted service (PowerSync Cloud) or can be self-hosted";
  "Self-Hosting" and "Cloud Instances" describe each.

Turnstile:
- [DOC] Cloudflare, "Mobile implementation": "On mobile devices, Turnstile works in mobile browsers
  without additional configuration"; "For native mobile applications, Turnstile does not run
  natively. Instead, you use a WebView". Cloudflare, "Supported browsers": "WebViews in mobile
  applications may have limited functionality compared to full browsers"; challenges "support major
  desktop and mobile browsers", without naming any. Cloudflare, "Hostname management": "Free users
  are entitled to a maximum of 10 hostnames per widget". Cloudflare, "Server-side validation":
  Siteverify returns the `hostname` "where the
  challenge was served" and the `action`; "Validate the action and hostname when specified"; a token
  "is valid for 300 seconds".

The web platform:
- [DOC] Next.js, "Blog": the newest release post is 16.4 (2026-10-06). "Self-Hosting": it self-hosts
  "on a Node.js server, Docker image, or static HTML files (static exports)". "Static Exports": a
  static export (`output: 'export'`) creates
  "an `out` folder with the HTML/CSS/JS assets"; features "that require a Node.js server", cookies,
  headers, redirects and server actions among them, "are not supported". "Route Handlers": "Route
  Handlers allow you to create custom request handlers for a given route using the Web Request and
  Response APIs". "Authentication": "Cookies should be set on the server"; database sessions keep data on the server, "with the user's
  browser only receiving the encrypted session ID".

## Decision
0. **Status.** Accepted in the pull request of #295, as its Done when requires; the maintainer's
   review before the merge is the control (ADR-ORG-004 §3, §4), as for ADR-ARCH-057.
1. **The surfaces.**

   | Surface | Where | Platform |
   |---|---|---|
   | The marketing site | `apps/site/` | Next.js, static export [DOC]. No sign-in, no call to the API or the identity host; it links to the web application and to where the field application is distributed (decision 2) |
   | The product's web application, for client companies and their members | `apps/web/` | Next.js on a Node.js server in a container [DOC] (decisions 3 and 6). One application; the screens it shows depend on the person's role in the organization, read from Access through the API. Online only: no local database, no PowerSync |
   | The platform operator's console | The identity host, `apps/api/src/hosts/SaasBtp.Identity` | As ADR-ARCH-050 decision 2 states, unchanged |
   | The sign-in pages, one sign-in UI for both clients | The identity host, at its own hostname | Decision 4 |
   | The field application | `apps/mobile/` | Android only, React Native on Expo with PowerSync (decision 2) |

   The pages the identity host already serves (the stop page, the requester's page, the console) are
   unchanged.
2. **The field application's platform.** This closes the open decision of `architecture.md` §8.
   - React Native through Expo, as React Native recommends [DOC]: Expo SDK 58 (React Native 0.88),
     Android 7 and later [DOC]; a development build, since PowerSync's native adapter does not run in
     Expo Go [DOC].
   - PowerSync's React Native SDK, `@powersync/react-native`, with `@op-engineering/op-sqlite` 1.17.0
     or later [DOC]; Android SDK 24 (Android 7.0) is PowerSync's minimum too [DOC].
   - Every local write reaches the source database through `uploadData`, sent to the platform's API,
     never to PowerSync [DOC]: each write passes the API's token and session checks (ADR-ARCH-043)
     and ADR-ARCH-051 decision 3's author check.
   - Android only; no iOS build.
   - The application's build and distribution (Expo's hosted build or local builds; Expo Submit to a
     Google Play track [DOC]) are chosen by the sub-issue that scaffolds the application: they are
     scaffolding (#295, Out of scope) and decide no protocol.
   - The PWA verdict of spike #3 (the removed ADR-ARCH-003) gates nothing any more, nor does spike
     #122's question.
3. **The web application's platform.** Next.js on a Node.js server, `next start` in a container,
   self-hosted [DOC]: its server is the BFF of decision 6, in Route Handlers [DOC]. The web
   application's own pages and scripts call neither the API nor the identity host's `/api/v1`; they
   call the web application's server only. The identity host's sign-in pages and check page, opened
   in the same browser, call their own host's `/api/v1` (decisions 4 and 7).
4. **Sign-in: OAuth 2.0's authorization code flow with PKCE, for both clients, on one sign-in UI of
   the identity host.**
   - **The custom grant is superseded.** The contact-code grant (`urn:saasbtp:grant-type:contact-code`,
     ADR-ARCH-042 decision 2, sign-in exchange row; ADR-ARCH-057 decision 2) has the client collect the
     person's credential, the code, and send it to the token endpoint: the resource owner password
     credentials grant's shape, which RFC 9700 §2.4 and RFC 10017 §7.3 forbid, the latter requiring a
     redirect-based flow for browser-based applications [DOC]. It is not registered. Sign-in is the
     authorization code grant, which OpenIddict recommends for end users [DOC].
   - **The sign-in pages.** The identity host's authorization endpoint runs in OpenIddict's
     pass-through (`EnableAuthorizationEndpointPassthrough`): OpenIddict validates the request first,
     and authenticating the person is the identity service's [DOC]. Its pages, on the identity host's
     hostname, in French first, carry TSK-1 and TSK-2 in one flow, before the redirect back to the
     client:
     - the contact; the Turnstile widget (decision 7); the code request (`POST /api/v1/sign-in/codes`,
       unchanged); the code; the operator's contact information (ADR-ARCH-050 decision 1);
     - the code checked as before: the same answers, identical before the contact is proved
       (BP002-R2), the same locks; the account looked up only after a correct code (ADR-ARCH-042
       decision 3);
     - for a contact no account holds, the creation question and its alternatives (BP002-AC-05,
       BP002-AC-57); nothing created unless the person confirms;
     - for a contact suspended by a pending recovery, the offer to stop it (`POST
       /api/v1/sign-in/stops`, unchanged);
     - right after a creation, still on the pages: the second contact offered, which the person may
       skip (BP002-D2); the phone-only notice when the only contact is a phone number; for a second
       contact, BP002-R6's warning, its code requested with a Turnstile token and entered, and the
       contact added. How the page adds it through the same handler as the signed-in addition
       (`contract.md` §3.2) is decided by the sign-in pages' sub-issue. No field of the token
       response tells the client of a creation.

     A correct code (and, for a contact no account holds, the confirmation) completes the
     authorization request: the pass-through signs the principal in to OpenIddict's scheme, which
     answers with the authorization code to the client's redirect URI [DOC].
   - **What stays open in the pages' lifecycle.** How the pages carry one authorization request across
     their steps (contact, widget, code, creation, second contact) is not documented: no page read
     says whether the authorization endpoint accepts a POST, nor how long a pushed authorization
     request's `request_uri` lives or whether it may serve twice [DOC]. The sign-in pages' sub-issue
     chooses among the request's parameters carried by the pages and validated again at each step, a
     pushed authorization request, or a cookie bounded to the sign-in steps; it establishes its choice
     by tests before any sign-in depends on it, BP002-R2's identical answers and a request altered
     between steps refused among them; a cookie, if chosen, is an ADR of its own, since it bears on
     ADR-ARCH-042 decision 2's account row. Whatever it chooses, the steps after the code is used
     (the creation, the second contact) stay bound to the account that code signed in to or created:
     an altered or replayed step never adds a contact to another account, nor reaches §3.2's handler
     for any account but that one.
   - **Cookies.** No cookie authenticates a person to the identity host or the API: ADR-ARCH-042
     decision 2's account row ("No cookie sign-in for persons"), which concerns ASP.NET Core
     Identity's sign-in manager on the identity host, holds. The BFF's cookies (decision 6) identify a
     session of the web application only, and neither host accepts them. The console's cookie is never
     read by the authorization endpoint or the sign-in pages.
   - **PKCE** is required of both clients, per client
     (`Requirements.Features.ProofKeyForCodeExchange` [DOC]), with S256 only (RFC 9700 §2.1.1, RFC
     8252 §6, RFC 10017 [DOC]): an authorization request with `code_challenge_method=plain`, or with
     none, is refused. No page read says whether OpenIddict accepts `plain`; the OpenIddict server's
     sub-issue establishes, from OpenIddict's documentation or source, how the server refuses it, and
     proves it. A code exchange without the verifier, or with a wrong one, is refused.
   - **The session's authorization** (amends ADR-ARCH-044 decision 2, whose sign-in exchange this
     replaces). The pass-through creates the session's OpenIddict authorization itself and sets its
     identifier on the principal, with `sid` equal to it, before signing in; OpenIddict then creates
     no ad-hoc authorization and attaches the authorization code and every token derived from it to
     that one [SRC]. One authorization per sign-in on a device, `sid` its identifier, as ADR-ARCH-044
     decision 2 states. An authorization whose code is never redeemed holds no access or refresh
     token, so neither host accepts anything of it; it is neither listed nor counted among the
     account's sessions (TSK-10), and the scheduler revokes it once its code has expired, then prunes
     it (ADR-ARCH-044 decision 7). The scheduler revokes it in a transaction of its own: it takes the
     authorization's (g) row `for update`, then reads again whether any token of the authorization
     other than the expired code exists, and revokes only if none does, so that a code exchange that
     committed meanwhile keeps its session. The authorization code's lifetime is OpenIddict's default, 5
     minutes [SRC], kept as decided here.
   - **The code exchange** (amends ADR-ARCH-057 decision 2's first bullet, in place of "the sign-in
     grant"). `POST /connect/token` with `grant_type=authorization_code`, the code, the redirect URI
     and the PKCE verifier, with the BFF's client assertion for the web client. A code is redeemed
     once [SRC]. The answer: an access token whose only audience is `saasbtp-api` and a refresh token,
     with the scopes `offline_access`, `api` and `identity`, and `sync` for the field client
     (decision 9), each registered with `RegisterScopes`. This restates, for the code exchange, the
     rule of the superseded bullet of ADR-ARCH-057 decision 2: a refresh's `scope` must be a subset
     of the granted scopes [SRC, ADR-ARCH-057], and it selects only the audience; the principal's
     scopes are never narrowed, so every refresh token keeps all the scopes granted at the exchange.
     ADR-ARCH-057 decision 2's refresh rules are otherwise unchanged: `scope=identity` gives
     `saasbtp-identity` only, any other refresh `saasbtp-api` only, except `scope=sync` (decision 9).
   - **Lock order** (amends ADR-ARCH-057 decision 5's sign-in placement). A sign-in at the
     authorization endpoint takes (b) for its contact and verifies the code; after a correct code, it
     looks the account up and takes (e) (a creation inserts it); then the identity service inserts the
     authorization and OpenIddict the authorization code's token. These two rows are new, so no other
     unit of work can hold them: a new row of (f) or (g) inserted after (e) is an exception to "A unit
     of work never writes a row of an earlier class than the last it holds without having locked it in
     its turn". Whether OpenIddict's insert joins the unit of work's transaction is [SRC]-level and
     established by tests; if it does not, a failure after the code was used is a lost answer, and the
     person asks for a new code (`contract.md` §5). The code exchange at the token endpoint takes (f)
     as OpenIddict redeems the code, then (g) `for share` to check the session, as a refresh does;
     that OpenIddict redeems before the identity service takes (g) is [SRC]-level, established by
     ADR-ARCH-057 decision 11's tests, extended to the exchange.
   - **Anonymous endpoints** (extends ADR-ARCH-057 decision 3's list): the authorization endpoint's
     pass-through and the sign-in pages, and the Turnstile check page of decision 7. Each is answered
     without the person scheme's token and without the console's cookie, and reads neither.
5. **The field client, `saasbtp-field`** (supersedes ADR-ARCH-057 decision 2's last bullet, its
   permissions, and the bullet granting the sign-in grant's scopes):
   - public (RFC 8252 §8.4), with no secret (§8.5) [DOC];
   - its authorization request in the system browser through Custom Tabs (RFC 8252 §5, §6, Appendix
     B.2), never in a WebView (§8.12) [DOC]: on Expo, `expo-web-browser`'s Custom Tabs and
     `expo-auth-session`, PKCE and S256 by default [DOC];
   - one redirect URI, a claimed `https` URI verified as an Android App Link (RFC 8252 §7.2; Android 6
     and later with Google services; `autoVerify` and `/.well-known/assetlinks.json` [DOC]), on a
     hostname other than the identity host's, since no page read states that Custom Tabs hands a
     navigation on the same host to the application; the hostname is chosen by the field sign-in
     sub-issue. If the return from Custom Tabs to the application fails on the field devices, the
     sub-issue stops and reports for a new decision; it does not fall back on its own to a private-use
     scheme (RFC 8252 §7.1);
   - permissions: the authorization and token endpoints; the `authorization_code` and
     `refresh_token` grants; the response type `code`; the scopes `api`, `identity` and `sync`
     (`offline_access` needs no permission [DOC]); the PKCE requirement; and, only if decision 4's
     sub-issue chooses a pushed authorization request, the pushed authorization endpoint's permission
     [DOC]; nothing else;
   - one refresh at a time on its one chain (ADR-ARCH-057 decision 2): PowerSync's `fetchCredentials`
     is serialized with the client's other refreshes;
   - its refresh token and access tokens kept with `expo-secure-store`, encrypted with Android's
     Keystore, not kept on uninstall, excluded from Auto Backup [DOC].
6. **The web client, `saasbtp-web`: the web application's server as a BFF** (RFC 10017 §6.1 [DOC]).
   - A confidential client (§6.1.3.1), authenticated with `private_key_jwt`, its public key attached to
     the application's `JsonWebKeySet` (OpenIddict, "Assertion-based client authentication" [DOC]).
     The private key is a secret of a Doppler project of its own, `saas-btp-web` (`stg`, `prd`), under
     ADR-ARCH-025's rule of one project per role, and is recorded in Bitwarden.
   - One redirect URI, an exact `https` URI of the web application.
   - Permissions: the authorization and token endpoints; the `authorization_code` and
     `refresh_token` grants; the response type `code`; the scopes `api` and `identity`; the PKCE
     requirement; and, only if decision 4's sub-issue chooses a pushed authorization request, the
     pushed authorization endpoint's permission [DOC]; nothing else. No `sync`.
   - Tokens only on the server, never in the browser (§6.1). A server-side session, the browser
     holding only its identifier (§6.1.2.3), in a cookie `Secure`, `HttpOnly`, `SameSite=Strict`,
     named with the `__Host-Http-` prefix (§6.1.3.2) [DOC]. The login transaction (`state`, the PKCE
     verifier) is held server-side under a separate cookie, `Secure`, `HttpOnly`, `SameSite=Lax`, since
     the callback is a navigation coming from the identity host; the session cookie is set by a
     same-site navigation after the callback.
   - CSRF: every state-changing request carries a custom request header the BFF requires
     (§6.1.3.3.2) [DOC].
   - The BFF forwards only to an allowlist: the API and the identity host's `/api/v1` (§6.1.3.6)
     [DOC].
   - Its tokens: the code exchange gives the `saasbtp-api` token; before an operation of the identity
     host, the BFF obtains a `saasbtp-identity` token by a refresh with `scope=identity`, and any other
     refresh gives a `saasbtp-api` token (ADR-ARCH-057 decision 2). One refresh at a time on the
     session's single chain: the BFF serializes the refreshes of each session.
   - Where the server-side session is stored is not decided here: it depends on the web host's
     deployment (one instance or several, restarts). The sub-issue that scaffolds the web application
     decides it, in an ADR if it adds a store or a database role; the properties above bind it.
7. **Turnstile** (amends ADR-ARCH-055 decision 1, the field client's bullet).
   - At sign-in, both clients show the widget on the identity host's sign-in pages in a full browser:
     the person's browser on the web, Custom Tabs on Android. The bullet's WebView sentence is
     superseded: Cloudflare states that Turnstile "works in mobile browsers without additional
     configuration" and that WebViews "may have limited functionality" [DOC]. Since Cloudflare names
     no browser, the field sign-in sub-issue verifies the widget on the field devices, in Custom Tabs,
     before it is relied on.
   - A code proving a new contact while signed in (TSK-3, TSK-6): the client opens the identity host's
     check page the same way (a top-level navigation on the web, Custom Tabs on Android). The page
     shows the widget and returns the token in the fragment, as ADR-ARCH-057 decision 10 does for the
     stop secret, to a return URI of the client other than its OAuth redirect URI: on the web, a page
     of the web application whose script posts the token to the BFF; on Android, an App Link of the
     application. The identity host accepts only the return URIs configured for each client, compared
     exactly. The widget thus stays bound to the identity host's hostname alone: one widget per
     environment, as ADR-ARCH-055 decision 1 decides.
   - The rest of ADR-ARCH-055 decision 1 holds.
8. **The client address of the code requests the BFF forwards: a named open part.** ADR-ARCH-055
   decision 7 holds unchanged. A code request that the BFF forwards for a signed-in person (TSK-3 to
   TSK-6, `POST /api/v1/me/codes`) must reach the identity host with the browser's address, for the
   per-IP limit (ADR-ARCH-055 decision 4, ADR-ARCH-057 decision 7) and Siteverify's `remoteip`. That
   address comes only from a source the identity host can authenticate, never from a header a client
   can set. The sub-issue that deploys the web application decides the topology from Coolify's and
   Traefik's current documentation, proves it by tests (a forged header ignored; two browsers behind
   the BFF counted apart; every other path unchanged), and writes the ADR that amends ADR-ARCH-055
   decision 7. Until then the BFF forwards no such request, since it would reach the identity host
   with the BFF's own address: on the web application, every operation that needs a code while signed
   in (adding, changing or removing a contact with its code, registering, replacing or removing the
   factor with every contact's code, a recovery that adds a contact, the check page) waits for that
   ADR; the offers of decision 13 do not.
9. **PowerSync's authentication with the identity service's tokens.**
   - A third audience (extends ADR-ARCH-057 decision 1 and ADR-ARCH-044 decision 1): a refresh by the
     field client with `scope=sync` is answered with an access token whose only audience is the sync
     audience, as ADR-ARCH-057 decision 2 does for `identity`. Its value is the one the PowerSync
     service requires, its instance URL on PowerSync Cloud or a configured audience self-hosted
     [DOC], and is never `saasbtp-api` or `saasbtp-identity`, so neither host accepts a token given to
     PowerSync, and PowerSync accepts neither host's. Every access token still carries exactly one
     audience.
   - PowerSync validates it against the identity host's JWKS (`/.well-known/jwks`), with ES256 and
     the `kid` it requires [DOC]; `sub` is the account, read in the sync configuration as
     `auth.user_id()` [DOC]; its 10 minutes (ADR-ARCH-044 decision 1) are within PowerSync's 60
     [DOC]. `fetchCredentials` returns that token and the service's endpoint [DOC].
   - PowerSync does not check the session (`sid`). If the service ends an open stream when its token
     expires, a device whose session has ended keeps downloading for at most 10 minutes, then its
     refresh is refused (ADR-ARCH-044 decision 4); writes are not exposed, since they go to the API
     (decision 2). That bounded exposure is accepted. Whether the service ends the stream is not
     stated [DOC]: the sub-issue that sets synchronization up establishes it before any data is
     synchronized, and, if the stream outlives the token, stops and reports for a new decision; the
     acceptance does not cover an unbounded exposure.
   - PowerSync's hosting (Cloud or self-hosted) and its sync configuration are decided with the first
     process that synchronizes data: BP-002 synchronizes none.
10. **The per-person protection of captures at rest** (what ADR-ARCH-051 decision 4 left to this
    decision; it amends that decision's rule for one case).
    - One local PowerSync database per person on the device, named from the person's `sub`, encrypted
      with SQLCipher through OP-SQLite [DOC], its key a random key per person kept in
      `expo-secure-store` [DOC]. The application opens only the current person's database
      (ADR-ARCH-051 decision 2). The databases and `expo-secure-store`'s data are both excluded
      from Android's Auto Backup and device transfer by the application's own backup rules: Expo
      excludes its secure store by itself only "If your app doesn't have any custom backup
      configuration" [DOC], so the custom rules exclude the secure store's data too, with
      `configureAndroidBackup` set to false, as Expo's page says. The key's option is read in
      `@powersync/react-native`'s README by the sub-issue that sets the storage up.
    - The guarantee that replaces "a key tied to the person's session" against another application
      or a modified client: the capture databases and the secure store's data are kept only in the
      application's internal app-specific storage, never in external storage. Other applications
      cannot access that storage, and Android removes it when the application is uninstalled
      (Android, "Access app-specific files" [DOC]). A client signed with another key cannot update
      the application and must take another package name (Android, "Sign your app" [DOC]): it runs as
      another application, so on a device that is not rooted it can read neither the databases nor
      the stored keys, and installing it in place of the genuine application means uninstalling that
      one, which removes them. Each person's key is, besides, encrypted under a Keystore key whose
      material never enters the application process (Android, "Android Keystore system" [DOC]); the
      key itself is decrypted into the genuine application's process when its database is opened.
      The page read names neither databases nor SharedPreferences, so the sub-issue that sets the
      storage up confirms on a device that both are in internal app-specific storage.
    - The residual risk: a rooted or compromised device, on which none of these protections is
      stated to hold by the sources read.
    - The amendment, which narrows ADR-ARCH-051 decision 4 on the maintainer's explicit acceptance
      in the /fix-issue 295 session on 2026-11-28: ADR-ARCH-051 decision 4's rule, "readable only
      with something of that person's session", is not met against another person using the genuine
      application on the device. The
      key is the application's, not the session's: a key bound to the session would make a person's
      captures unreadable offline once their session expires, against BP002-D4. Against that person,
      the guarantee rests on ADR-ARCH-051 decision 2, the application opening only the current
      person's database.
    - What stays open, with why: how long another person's captures are kept on a shared device,
      because it is a business rule (BP002-D4 keeps them for their author; any limit discards
      captures), the maintainer's to state in `process.md`.
11. **The client packages.** `packages/api-client` is generated from `apps/api/openapi/v1.json`
    (ADR-ARCH-018 decision 4) and `packages/identity-client` from `apps/api/openapi/identity-v1.json`
    (ADR-ARCH-057 decision 9): generated from the committed documents, never edited by hand, never
    the reverse. One generator for both, chosen when the first is generated (ADR-ARCH-018 decision 4,
    unchanged). Their consumers: the field application (both) and the web application's server (both).
    The browser and the marketing site consume neither.
12. **What else the client platform settles.** The factor's 12 digits are typed on a numeric keypad
    in both applications (ADR-ARCH-048's table). Device attestation stays not decided (ADR-ARCH-055,
    Alternatives).
13. **Which surface carries each client part of BP-002** (`contract.md` §8, §9):

    | Part | Carried by |
    |---|---|
    | Signing in needs a connection: nothing sent offline, the text shown (BP002-R16, BP002-AC-07) | Both applications, before the sign-in pages are opened |
    | The creation question and its alternatives (BP002-AC-01, AC-02, AC-05, AC-57) | The sign-in pages |
    | At creation, the second contact offered, the phone-only notice, BP002-R6's warning (BP002-AC-01 to AC-03) | The sign-in pages |
    | The offer to stop a suspending recovery at sign-in (BP002-AC-37, AC-53) | The sign-in pages |
    | The Turnstile widget at sign-in | The sign-in pages |
    | The second contact suggested again later, with the phone-only notice (BP002-AC-08); how often is `process.md`'s open question | Both applications |
    | Offering to change the last contact (BP002-AC-27), the self-service recovery (BP002-AC-28) | Both applications; on the web application, the operation offered waits for decision 8's ADR when it needs a code |
    | The Turnstile widget for a code proving a new contact while signed in | The check page (decision 7), opened by the field application; by the web application once decision 8's ADR is accepted |
    | Refreshing one at a time, `scope=identity` before an operation of the identity host | The field application; the web application's server |
    | Captures kept per author, sent and shown only for the current person, the text at sign-out, the protection at rest (BP002-AC-62 to AC-64, BP002-D4) | The field application only; the web application captures nothing offline |
14. **Verification**, by the sub-issues that implement each part (this ADR changes no code):

    | Requirement | Verification |
    |---|---|
    | PKCE | A code exchange without a verifier, or with a wrong one, refused; an authorization request with `code_challenge_method=plain`, or without a challenge, refused |
    | Redirect URIs | An authorization request with a redirect URI not registered exactly, refused |
    | The BFF's authentication | `saasbtp-web`'s exchange refused without a valid client assertion |
    | Permissions | Each client refused a grant, an endpoint or a scope outside its permissions, `sync` for the web client among them; the contact-code grant refused |
    | Audiences | The code exchange answered `saasbtp-api` only; a sync-audience token refused by both hosts |
    | The sign-in pages | BP002-R2's identical answers, as `contract.md` §4 states; no cookie set for a person; the console's cookie ignored; each new anonymous endpoint answered without a token; the creation flow, the second contact and the notices before the redirect; a request altered between steps refused; after the code is used, an altered or replayed step adding no contact to another account |
    | The session's authorization | `sid` equal to the authorization created by the pass-through; an authorization whose code is never redeemed neither listed nor accepted, then revoked |
    | Lock order | A sign-in at the authorization endpoint concurrent with a signed-in operation proving its contact, and a code exchange concurrent with ending that session, each without a deadlock |
    | The BFF | The cookies' attributes; the CSRF header required; the allowlist; the sign-in round trip, the callback included; refreshes serialized per session; the identity token obtained by `scope=identity` |
    | The field client | The sign-in in Custom Tabs, never a WebView; the return to the application from Custom Tabs on the field devices; the Turnstile widget at sign-in on those devices; `fetchCredentials` serialized with the other refreshes |
    | The check page | The token returned only to a return URI configured for the client, compared exactly |
    | PowerSync | A sync token accepted by PowerSync, `typ` `at+jwt` included; an open stream ended at the token's expiry, before any data is synchronized |
    | Scopes | After a refresh with `scope=identity` or `scope=sync`, the next refresh token still grants every scope granted at the exchange |
    | Unredeemed authorizations | Revoked by the scheduler once their code has expired; a code exchange concurrent with the scheduler's revocation keeps its session, without a deadlock |
    | Captures at rest | A person's database unreadable with another person's key; the databases and the secure store's data both excluded from Auto Backup; both in internal app-specific storage on the field devices |

## Consequences
- Decisions in force that this ADR changes:
  - ADR-ARCH-042 decision 2: the sign-in exchange row is superseded (decision 4). Its account row
    holds.
  - ADR-ARCH-044 decision 1: extended with the sync audience (decision 9). Decision 2: amended, the
    authorization created by the authorization endpoint's pass-through (decision 4).
  - ADR-ARCH-051 decision 4: decided by decision 10, its rule narrowed for another person on the
    genuine application on the maintainer's explicit acceptance, its guarantee against another
    application or a modified client stated, the retention of another person's captures left open
    and a rooted or compromised device stated as the residual risk.
  - ADR-ARCH-055 decision 1: the field client's bullet amended (decision 7). Decision 7 is unchanged
    (decision 8).
  - ADR-ARCH-057 decision 1: extended with the sync audience. Decision 2: its first bullet amended
    (the code exchange in place of the sign-in grant), its bullet on the sign-in grant's scopes and
    its last bullet (the field client's permissions) superseded by decisions 4 and 5. Decision 3: its
    list of anonymous endpoints extended. Decision 5: the sign-in's placement amended.
  - ADR-ARCH-018 decision 4: applied to a second package, `packages/identity-client`.
- The open sub-issues of #255 whose bodies this changes (they are not edited here):
  - #271 (the clients, their permissions and PKCE, the authorization endpoint and its pass-through,
    the contact-code grant no longer registered);
  - #272 (the sign-in moves from the custom grant to the authorization endpoint's sign-in pages and
    the code exchange; the creation flow on the pages);
  - #270 (the code request from the sign-in pages);
  - #268 (the widget's places: the sign-in pages and the check page);
  - #269 (the BFF's forwarded code requests wait for decision 8's ADR);
  - #273 (the refresh after a code exchange; the sync audience);
  - #274 (the anonymous endpoints added; the BFF as a caller);
  - #283 (the stop at sign-in offered on the sign-in pages);
  - #289 (the lock order's new sign-in placement and the code exchange).
- New work to derive: the identity host's sign-in pages and check page; the field application's
  scaffolding, sign-in and local storage; the web application's scaffolding, its BFF and its session
  store; the deployment of the web application, with decision 8's ADR; the marketing site; the two
  client packages; the registration of `saasbtp-web` and the Doppler project `saas-btp-web`.
- Spike #122 ("Prove the web framework for the offline PWA field client") no longer gates the field
  client's platform.
- Every client screen of BP-002 is now carried by a named surface (decision 13); BP-002's contract
  §8 and §9 no longer wait for a decision.
- The maintainer creates the Doppler project `saas-btp-web` and the BFF's key pair, recorded in
  Bitwarden, when the web application is first deployed.

## Alternatives considered
- **The BFF with the contact-code grant.** Rejected: a direct credential grant, which RFC 9700 §2.4
  and RFC 10017 §7.3 forbid [DOC].
- **A browser-based public client.** Rejected: "not recommended for business applications,
  sensitive applications, and applications that handle personal data" (RFC 10017 §6.3.4.3) [DOC].
- **A token-mediating backend.** Rejected: RFC 10017 §6.2.4.4 recommends evaluating a full BFF first,
  and a full BFF is viable here [DOC].
- **A WebView for the field sign-in, or for the widget.** Rejected: RFC 8252 §8.12 for the
  authorization request; Cloudflare's limited WebView support for the widget [DOC].
- **An offline PWA as the field client.** Rejected by the maintainer's direction for an Android
  application.
- **A private-use URI scheme for the field redirect.** Not chosen: RFC 8252 §7.2 prefers a claimed
  `https` URI where possible [DOC]; decision 5 says what happens if the claimed URI fails on the
  devices.
- **A client secret for the BFF.** Not chosen: OpenIddict recommends `private_key_jwt` and keeps
  client secrets for backwards compatibility [DOC].
- **A field of the token response telling the client of a creation.** Rejected by the maintainer's
  direction: the creation flow is on the sign-in pages.
- **The API's audience for PowerSync.** Rejected: a token given to PowerSync would be accepted by the
  API.
- **A key bound to the person's session for the captures at rest.** Rejected: captures would be
  unreadable offline once the session expires, against BP002-D4 (decision 10).
- **Deciding the BFF's network path to the identity host here.** Rejected by the maintainer's
  direction: decided from Coolify's and Traefik's documentation by the web application's deployment
  (decision 8).

## References
Read on 2026-11-28:
- IETF: https://www.rfc-editor.org/info/bcp212;
  https://datatracker.ietf.org/doc/draft-ietf-oauth-browser-based-apps/;
  https://www.rfc-editor.org/rfc/rfc10017.txt; https://www.rfc-editor.org/rfc/rfc8252.txt;
  https://www.rfc-editor.org/rfc/rfc9700.txt.
- OpenIddict: https://documentation.openiddict.com/introduction;
  https://documentation.openiddict.com/guides/choosing-the-right-flow;
  https://documentation.openiddict.com/configuration/proof-key-for-code-exchange;
  https://documentation.openiddict.com/configuration/application-permissions;
  https://documentation.openiddict.com/configuration/assertion-based-client-authentication;
  https://documentation.openiddict.com/configuration/pushed-authorization-requests. Source, tag 7.9.0:
  `src/OpenIddict.Server/OpenIddictServerHandlers.cs`, `OpenIddictServerHandlers.Protection.cs`,
  `OpenIddictServerHandlers.Exchange.cs`, `OpenIddictServerHandlers.Authentication.cs`,
  `OpenIddictServerOptions.cs`.
- React Native: https://reactnative.dev/docs/environment-setup.
- Expo: https://docs.expo.dev/versions/latest/;
  https://docs.expo.dev/develop/development-builds/introduction/;
  https://docs.expo.dev/versions/latest/sdk/securestore/; https://docs.expo.dev/develop/authentication/;
  https://docs.expo.dev/versions/latest/sdk/webbrowser/;
  https://docs.expo.dev/versions/latest/sdk/auth-session/;
  https://docs.expo.dev/linking/android-app-links/; https://docs.expo.dev/eas/build/introduction.md;
  https://docs.expo.dev/build-reference/local-builds.md;
  https://docs.expo.dev/deploy/submit-to-app-stores.md.
- PowerSync: https://docs.powersync.com/client-sdks/reference/react-native-and-expo;
  https://docs.powersync.com/client-sdks/frameworks/expo-go-support;
  https://docs.powersync.com/resources/supported-platforms;
  https://docs.powersync.com/client-sdks/advanced/data-encryption;
  https://docs.powersync.com/configuration/app-backend/client-side-integration;
  https://docs.powersync.com/intro/setup-guide; https://docs.powersync.com/configuration/auth/overview;
  https://docs.powersync.com/configuration/auth/custom;
  https://docs.powersync.com/sync/streams/parameters; https://docs.powersync.com/intro/self-hosting;
  https://docs.powersync.com/configuration/powersync-service/cloud-instances.
- Android: https://developer.android.com/develop/ui/views/layout/webapps/overview-of-android-custom-tabs;
  https://developer.android.com/training/app-links;
  https://developer.android.com/privacy-and-security/keystore;
  https://source.android.com/docs/security/app-sandbox;
  https://developer.android.com/studio/publish/app-signing;
  https://developer.android.com/training/data-storage/app-specific.
- Cloudflare: https://developers.cloudflare.com/turnstile/get-started/mobile-implementation/;
  https://developers.cloudflare.com/cloudflare-challenges/reference/supported-browsers/;
  https://developers.cloudflare.com/turnstile/additional-configuration/hostname-management/;
  https://developers.cloudflare.com/turnstile/get-started/server-side-validation/.
- Next.js: https://nextjs.org/blog; https://nextjs.org/docs/app/guides/self-hosting;
  https://nextjs.org/docs/app/guides/static-exports;
  https://nextjs.org/docs/app/getting-started/route-handlers;
  https://nextjs.org/docs/app/guides/authentication.
