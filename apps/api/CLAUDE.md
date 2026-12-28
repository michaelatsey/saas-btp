# API - .NET modular monolith

Conventions specific to `apps/api`. Repository-wide rules are in the root `CLAUDE.md`; the
layout is ADR-ARCH-020, a module's structure and the location of its tests ADR-ARCH-034, the
HTTP surface ADR-ARCH-018, the migrations ADR-ARCH-019 and the test conventions ADR-ARCH-021.

Run every command from the repository root. The solution file is `SaasBtp.slnx`; the SDK
version and the test runner are set by `global.json`.

## Build and test

```bash
dotnet restore SaasBtp.slnx
dotnet build SaasBtp.slnx -c Release --no-restore
scripts/ci/test-api.sh --solution SaasBtp.slnx -c Release --no-build
```

- These are the commands of `.github/workflows/ci-api.yml`. Keep the two in step.
- Build in `Release`: `Directory.Build.props` turns warnings into errors in that
  configuration only.
- Run the tests through `scripts/ci/test-api.sh`, never through `dotnet test` directly: the
  script checks that Docker is reachable, then passes its arguments to `dotnet test`.
- `dotnet test` runs on Microsoft Testing Platform: the solution is passed with
  `--solution`, a single project with `--project`.
- While iterating, run one test project:
  `scripts/ci/test-api.sh --project <path to its .csproj> -c Release --no-build`. A run given
  `--project` without `--solution` passes the full suites waiting for the machine's Docker lock
  (`scripts/ci/docker-lock.sh`, issue #495); it still waits for the workload holding it. The
  verification before a review or a push runs the whole solution, as above.
- The tests need Docker running: the integration tests start PostgreSQL through
  Testcontainers. When Docker is unreachable the script stops with `Docker is unavailable`
  and runs no test. That is the state of the machine, not a defect of the change being
  verified: report it instead of changing code.
- A skipped test fails the run: `Directory.Build.props` passes `--fail-skips on` to every
  test project, so a `Skip =` is reported as a failed test.
- `Explicit = true` no longer keeps a test out of the verification: the same file passes
  `--explicit on`, so an explicit test runs like any other. A test that must not run on
  every pull request (slow, or touching an external service) needs another way to be kept
  out, decided explicitly.
- Never pass `--fail-skips` or `--explicit` on the command line: both are already set, and
  an option given twice stops the run with `Zero tests ran` and exit code 5.
- `OnlyIdentityReferencesOpenIddictOrAspNetCoreIdentity` (`SaasBtp.Architecture.Tests`) reads the
  build output of every project of the repository (ADR-ARCH-058): build the whole solution in the
  configuration the tests run in before running that project alone. A missing output fails the
  test; an output older than its sources is read as it stands.

## OpenAPI contract

The build writes `apps/api/openapi/v1.json`, the API host's document, and
`apps/api/openapi/identity-v1.json`, the identity host's (ADR-ARCH-057 decision 9); ADR-ARCH-018
sets the rules of the contract. CI checks both.

- A build that has nothing to compile does not write the file again. After deleting it or
  editing it by mistake, rebuild with `--no-incremental`.

## Run

```bash
docker compose -f infra/docker/compose.dev.yml up -d
export ConnectionStrings__SaasBtp="Host=127.0.0.1;Port=5432;Database=postgres;Username=saasbtp_api;Password=$SAASBTP_API_PASSWORD"
dotnet run --project apps/api/src/hosts/SaasBtp.Api -- --urls http://127.0.0.1:5080
```

- The API connects as `saasbtp_api`, as on a Supabase project: it owns nothing and is subject
  to row level security (ADR-ARCH-028). Never connect it as `postgres`, which bypasses the
  policies.
- Compose reads `POSTGRES_PASSWORD`, `SAASBTP_MIGRATOR_PASSWORD` and `SAASBTP_API_PASSWORD`
  from `infra/docker/.env`: it resolves `.env` next to the first file given with `-f`, and
  refuses to start without any of them. The file is ignored by Git; it holds three lines,
  `POSTGRES_PASSWORD=<a local password>`, `SAASBTP_MIGRATOR_PASSWORD=<a local password>` and
  `SAASBTP_API_PASSWORD=<a local password>`. Export the API's in the shell that runs the API,
  and the runner's in the shell that runs the runner.
- When the data volume is created, the container runs `infra/supabase/roles.sql`, unchanged,
  then gives `saasbtp_migrator` and `saasbtp_api` the two passwords
  (`infra/docker/initdb/20-role-passwords.sh`). The passwords, the roles and the `initdb`
  arguments apply only then. A volume created before the roles has neither role: recreate it
  once, after adding the two lines to `.env`. The same applies to changing any of them:
  `docker compose -f infra/docker/compose.dev.yml down --volumes`, then `up -d` and the Migrate
  step.
- The API starts with no database configured: `/health/live` answers 200 and
  `/health/ready` answers 503 until `ConnectionStrings__SaasBtp` points to a reachable
  database.
- The API validates the identity host's access tokens (ADR-ARCH-043) and needs three settings, which
  are not secrets: `AccessToken__Issuer`, the identity host's issuer exactly as its discovery
  document states it, trailing slash included; `AccessToken__Audience`, `saasbtp-api`; and
  `AccessToken__JwksUri`, the `jwks_uri` of the same document. With one missing, another audience, or
  an issuer or a JWKS address that is not an absolute https URI, every request is answered 500,
  health endpoints included, and the log names the setting. A local run points them at the staging
  identity host: a local http one is not accepted.
- It accepts a token of type `at+jwt`, for that one audience, whose session (`sid`) is active, read from
  the database at each request, with no cache: 401 when it is not, 500 when it cannot be read. An
  anonymous endpoint reads no token. A local
  run therefore refuses a staging token, whose session is not in the local database.
- Every unit of work of a module takes its account's shared lock and reads the session again before any
  statement of the module (ADR-ARCH-054 decision 4). The host registers that re-check as an instance,
  before the modules (`Authentication/AccessTokenAuthentication.cs`); without it, no unit of work runs.

The identity host (ADR-ARCH-042 decision 1) starts with no setting in Development, and with only
`ClientAddress__KnownProxy` elsewhere outside Production (below). Its one
dependency is the database its Identity context connects to, as `saasbtp_identity` (ADR-ARCH-053
decision 1), through `ConnectionStrings__SaasBtp`, read from its own Doppler project in a
deployment: `/health/live` answers 200, and `/health/ready` answers 503 until that connection string
points to a reachable database and the field client is registered, and the web client too when its
settings are set (below):

```bash
dotnet run --project apps/api/src/hosts/SaasBtp.Identity -- --urls http://127.0.0.1:5081
```

It runs OpenIddict's server (#271) and reads these settings, from the `saas-btp-identity` Doppler
project in a deployment:

- `Identity__FieldClient__RedirectUri`: the one redirect URI of the field client `saasbtp-field`,
  an absolute `https` URI without a fragment (ADR-ARCH-059 decision 5). The host writes the client to
  the store once it has started, in its own unit of work, and tries again every 5 s on a failure;
  `/health/ready` answers 503 until it is written. In Production, a missing or invalid value refuses
  the start; elsewhere the host starts, logs the refusal and is not ready.
- `Identity__WebClient__RedirectUri` and `Identity__WebClient__PublicKey`, not secrets: the web client
  `saasbtp-web`, the web application's server, confidential and authenticated with `private_key_jwt`
  (ADR-ARCH-059 decision 6). The first is its one redirect URI, an absolute `https` URI without a
  fragment, compared exactly. The second is its public key: one PEM block labelled `PUBLIC KEY` (as
  `openssl pkey -pubout` writes it) of an ECDSA key on P-256, so the BFF signs its client assertions
  ES256; a private key, an RSA key or another curve is refused. Each assertion is typed
  `client-authentication+jwt` (OpenIddict 7.9.0 refuses one typed `JWT`), its `iss` and `sub`
  `saasbtp-web`, its audience the host's issuer (below). The private key is the BFF's alone, in
  the `saas-btp-web` Doppler project and Bitwarden, never in `saas-btp-identity`. The two settings are
  all or nothing. With neither, the web client is not configured: the host logs so, writes nothing for
  it, and starts and is ready without it, so that a deployment with no web application yet keeps its
  identity host; a row an earlier start wrote stays in the store, so removing the settings does not
  revoke the client. With either set, the host writes the client to the store as it writes the field
  client, and on the same terms: once started, in its own unit of work, again every 5 s on a failure,
  `/health/ready` 503 until written; in Production a missing or invalid value refuses the start;
  elsewhere the host starts, logs the rules broken (never the value), writes the field client still,
  and is not ready. The key set holds one key and the row is written at start: rotating the key means
  changing the setting, restarting the host and switching the BFF's private key together, and web
  sign-ins and refreshes fail in between.
- `Identity__SigningCertificates__<n>` and `Identity__EncryptionCertificates__<n>`, secrets: each a PEM
  bundle, the certificate followed by its unencrypted PKCS#8 private key (`-----BEGIN CERTIFICATE-----`
  then the `PRIVATE KEY` block). A signing certificate holds an ECDSA key on P-256, so that tokens are
  signed ES256 (ADR-ARCH-044 decisions 1 and 6), with the `digitalSignature` key usage or none; an
  encryption certificate holds an RSA key, with the `keyEncipherment` key usage or none. Indexes 0
  and 1 carry the two certificates of a rotation. In every environment a certificate of the wrong key
  type, or a setting that is not such a bundle, refuses the start, naming the setting.
- The host orders the signing certificates itself at start (ADR-ARCH-060): the valid ones, the
  furthest `NotAfter` first, the first signing; then the not-yet-valid ones, published in the JWKS;
  an expired one is not registered, and is logged. With certificates configured and none valid now,
  the host refuses to start, in every environment.
- Outside Production, a kind with no certificate gets OpenIddict's ephemeral key (ES256 for signing,
  RSA-OAEP for encryption), lost at each restart. Outside Development, `/health/ready` then answers
  503. In Production nothing replaces a missing certificate: the host refuses to start with none
  (ID0085, ID0086), with no valid encryption certificate (ID0087), or with a certificate bearing the
  subject of OpenIddict's development certificates.
- OpenIddict requires HTTPS outside Development; a local run in Development is accepted over http.
- `POST /connect/token` answers two grants, in one transaction per request. The code exchange gives an
  access token whose only audience is `saasbtp-api`. The refresh gives one audience by its `scope`:
  `identity` alone, `saasbtp-identity`; `sync` alone, the sync audience; any other, `saasbtp-api`; the
  next refresh token keeps every scope granted at the exchange (ADR-ARCH-057 decision 2, ADR-ARCH-059
  decisions 4 and 9). Every refresh token of a session expires 30 days after the sign-in, and no access
  token expires later than that (ADR-ARCH-089). A refresh for
  a session that has ended or an account that no longer exists is refused `invalid_grant`. A refresh
  token is accepted again for 30 seconds after its first use; reused later, it ends its session
  (ADR-ARCH-044 decisions 3 and 4). Both hold until the session's 30 days, whenever the scheduler ran: it
  keeps a used refresh token until it expires (ADR-ARCH-072). An authorization code exchanged again within
  its 5 minutes, a second exchange racing the first included, is refused and ends its session; presented
  after them, it is refused as expired and ends nothing (ADR-ARCH-061 decision 7).
- `Identity__SyncAudience`, not a secret: the audience the PowerSync service requires (ADR-ARCH-059
  decision 9). Unset or blank, a refresh with `scope=sync` is refused `invalid_scope` and every other
  one is answered. In every environment, an audience with white space in it, or equal to
  `saasbtp-api` or `saasbtp-identity` whatever its case and trailing slashes, refuses the start,
  naming the setting.
- Every endpoint requires a signed-in person unless it declares itself anonymous with `AllowAnonymous`
  (the fallback policy of ADR-ARCH-057 decision 3, `Authentication/PersonAuthentication.cs`, #274): an
  access token this host signed, for `saasbtp-identity` alone, of a session that is active and less than
  30 days old, read from the database at each request. Anything else is 401 with a bare `Bearer`
  challenge, a path nothing serves included; a session that cannot be read is 500. An anonymous endpoint
  reads no token.
- The issuer of its tokens, stated and accepted, is the `https` origin `Messages__IdentityOrigin` (below)
  with a trailing slash, whatever host a request names (`Server/ServerIssuer.cs`). Unset, outside
  Production only, it is `http://localhost/`: a deployed environment must set it.
- OpenIddict's log categories never go below `Debug`, whatever `Logging__LogLevel__*` says: at `Trace`
  it writes the raw tokens it validates and issues (`Server/TokenLogFloor.cs`, contract.md section 6).

- The compose database gives `saasbtp_identity` no password (`20-role-passwords.sh` sets the
  other two): the role cannot log in locally, and a local run of the identity host answers
  `/health/ready` with 503.
- The identity host reads one setting, not a secret, when it is first used and not at start: the
  destination list of ADR-ARCH-055 decision 2, the country calling codes a phone number may have,
  one per variable, `Contacts__Destinations__0=+225` in production, and `Contacts__Destinations__0=+225`
  with `Contacts__Destinations__1=+33` in staging. With none, or one not written `+` then a known
  country code, reading the list fails and names `Contacts:Destinations`; an SMS then fails to send,
  before any request.
- The Turnstile verifier (ADR-ARCH-055 decision 1) reads two settings, also when it is first used and
  not at start: `Turnstile__SecretKey`, a secret, the secret key of the environment's one widget, and
  `Turnstile__Hostname`, the identity host's own hostname, which Siteverify's answer must name
  (ADR-ARCH-059 decision 7). The maintainer creates the widget in Cloudflare's dashboard per
  environment and puts its secret in the `saas-btp-identity` Doppler project and in Bitwarden
  (ADR-ARCH-055, Consequences). With a blank secret, or a hostname that is not a DNS host name,
  resolving the verifier fails and names both settings.
- The sign-in pages (#318) answer `GET` and `POST /connect/authorize` once OpenIddict has validated the
  authorization request, in its unit of work. They read `Turnstile__SiteKey`, not a secret, the public key
  of the same widget, at each request, and the `Messages` group: with either unset, every page answers 500
  with no body and logs a Warning naming the setting. They also resolve the verifier's two settings above
  at each request: with those invalid, every page answers 500 with no body, logged at Error. The pages keep no state: each step is bound to the
  request by a value under a key the host makes at start and keeps in memory, so a restart refuses the
  sign-ins in progress, which start again from the application. Their own fields are removed from the
  request before OpenIddict logs it. The pages are Razor components rendered as static HTML, in the
  module's `SaasBtp.Identity.Pages`, which only `SaasBtp.Identity.Adapters` references (ADR-ARCH-071);
  their texts are `SignInPageTexts`', in Features. Right after a creation, before the redirect, they offer a
  second contact (#319, ADR-ARCH-073): its code is requested and the contact added through the handlers of
  the signed-in requests, for the account just created, which an encrypted field of the pages carries.
  « Plus tard », or the contact added, ends that flow with the redirect.
- The Turnstile check page (#317) answers `GET` and `POST /check`, anonymous and absent from the OpenAPI
  document (ADR-ARCH-059 decisions 4, 7 and 14). A client opens it with `client_id` and `return_uri` in the query
  for a code proving a new contact while signed in; the page shows the widget with the action `new_contact_code`,
  and its form posts the pair back with the token. The pair is accepted only when configured, compared exactly as
  written: the page then answers 303 to the return URI with `#token=<token>` in its fragment, never in a path or a
  query, and does not verify the token, which `POST /api/v1/me/codes` does. Any other pair is 400 with no body and
  no `Location`. Every answer, a failure's included, is `no-store`, `no-referrer`, and sets no cookie; the page
  reads no token and no cookie, and logs no field of the request. Its settings, not secrets, are read at each
  request: `CheckPage__ReturnUris__<n>__ClientId` and `CheckPage__ReturnUris__<n>__Uri`, one entry per return URI,
  each naming its client (`saasbtp-field`, `saasbtp-web`), each `Uri` an absolute `https` URI without a fragment,
  in printable ASCII (punycode host, percent-encoded path), and never an OAuth redirect URI (ADR-ARCH-059 decision
  7). A return URI on the origin and path of a redirect URI, compared parsed, whatever the case, a default port, a
  query or a trailing slash, is never accepted, and each request on it logs a Warning naming
  `CheckPage:ReturnUris`: the redirect URIs of `Identity__FieldClient__RedirectUri` and
  `Identity__WebClient__RedirectUri`, and, with a database, every redirect URI the store holds, read at each
  request in a unit of work of its own, so that a client an earlier start wrote, whose settings were since removed,
  is still refused. A store that cannot be read answers 500 with no body. With no entry, every request is refused;
  with an entry that breaks the rule, every request answers 500 with no body and a Warning naming the setting.
  Without `Turnstile__SiteKey`, the page answers 500 with no body and a Warning naming the setting; a post with a
  token is still returned, the site key being the page's alone. The staging values are set by the sub-issues that
  own each return URI. The widget's mode, Managed, is a setting of the environment's one widget in Cloudflare's
  dashboard, not of the page.
- The operator console (ADR-ARCH-050 decision 2, ADR-ARCH-074, #285) is served under `/console`, absent from
  the OpenAPI document: `GET /console/sign-in` and `GET /console/enrol`, their JSON posts, and the console's one
  script `GET /console/passkey.js` are anonymous; `GET /console` and `POST /console/sign-out` need the console's
  cookie `__Host-console` (with `__Host-console-passkey`, the passkey ceremony's), which no person endpoint
  reads. The session's tickets and both cookies' Data Protection keys live in the host's memory: a restart signs
  every operator out. A sign-in on a browser that holds a console session ends that session. The ceremony's
  state stays in its own cookie, so the anonymous options requests store nothing on the host. The passkeys'
  relying party is `Messages__IdentityOrigin`'s host; with the `Messages` group unset, every anonymous console
  endpoint answers 500 with no body and logs a Warning naming it, and `GET /console` and `POST /console/sign-out`
  answer 401, since no sign-in can start. Under the same cookie, `GET` and `POST /console/disputes` record a dispute
  against the notice named by its recipient contact, subject and date (201 with the dispute's address, 404 when no
  notice matches, 422 for a field), and `GET /console/disputes/{id}` reads the disputed account's notices and delivery
  statuses, recipients masked (ADR-ARCH-081, #288).
- The console's assisted request (`GET` and `POST /console/assisted`) returns from the check page under the
  client identifier `saasbtp-console`, with `<IdentityOrigin>/console/assisted` as its URI in
  `CheckPage:ReturnUris`. It counts in no address's code requests (ADR-ARCH-056 decision 1). The requester
  enters the code on `/assisted`, which is anonymous.
- The stop page (ADR-ARCH-049 decisions 3 and 4, ADR-ARCH-080, #284) is served at `GET /stop`, with its one script
  `GET /stop/page.js` and its JSON posts `POST /stop/notice`, `POST /stop/code` and `POST /stop`: anonymous,
  unversioned and absent from the OpenAPI document. A stop link carries its secret in the fragment, and the script
  posts it in a body of at most 4 KB: never put it in a path, a query or a log. Neither Turnstile, the daily ceilings,
  a contact's lock nor the client address's limits apply to it. An accepted stop code counts in the day's SMS notices;
  one whose count cannot be written logs an Error naming the notice and the provider's message. With the `Messages`
  group unset, each of them answers 500 with no body and logs a Warning naming it.
- The sign-in, check, stop and `/assisted` pages share one document, `PageView`, and link `GET /pages.css` and
  `GET /favicon.ico`, anonymous constants of the module (`Features/PageAssets/`, ADR-ARCH-091); the stylesheet loads the
  two fonts of `/fonts/` (ADR-ARCH-092). The operator console links none of them. Never write a `style` attribute or
  element: their policy allows styles, images and fonts from `'self'` alone. The stylesheet's variables are a copy of `design/registry.json`, compared by `PageStylesheetTests`: change both. A browser keeps a
  font for a week: a font that changes takes a new path (`PageFonts`). The layout is the web application's first page's,
  words included (`design/README.md`): change both, `apps/web/e2e/hosts-alike.spec.ts` compares them. Under 64rem or with a
  coarse pointer a control answers over 48px beyond its 36px drawing: two are 20px apart. A text shown as a
  message gets its status in `PageTexts`, and in the stop page's script for an outcome. After any change of a page, the
  stylesheet, the stop page's script or a policy, run `IdentityPagesFixtureTests` with `UPDATE_IDENTITY_PAGES=1`, commit
  `apps/web/e2e/identity-pages/`, and run the web application's screen tests, which measure those files.
- The maintainer creates an operator account with the host's own binary, which serves nothing then:
  `dotnet run --project apps/api/src/hosts/SaasBtp.Identity -- create-operator "<display name>"` locally, or
  `docker exec <container> dotnet SaasBtp.Identity.dll create-operator "<display name>"` in a running
  container, never as a container whose output a platform collects. It needs `ConnectionStrings__SaasBtp` and
  the whole `Messages` group, set and valid (`Messages__IdentityOrigin` is the passkeys' origin); without either
  it writes the reason to the standard error and exits 1, as it does without the display name. It writes to the terminal the enrolment link `<origin>/console/enrol#<secret>`,
  single use, valid one hour, which the operator opens to create the passkey.
- The delivery port (ADR-ARCH-045) reads three groups, from the `saas-btp-identity` Doppler project
  in a deployment, and checks them when the host starts, naming the setting and never its value:
  - `Messages__PlatformName`, `Messages__OperatorPhone`, `Messages__OperatorEmail` and
    `Messages__IdentityOrigin`: the placeholders of contract.md section 7 (`{nom}` at most 12
    characters, `{tél}` in E.164, `{e-mail}`) and the identity host's `https` origin, at most 22
    characters with its scheme, so that a stop link holds in an SMS (ADR-ARCH-080). Not secrets.
    `Messages__OperatorPhone` and `Messages__OperatorEmail` are the operator's contact information
    (ADR-ARCH-050 decision 1), the one source for the notices and for the sign-in pages:
    `GET /api/v1/operator` answers them anonymously as `phone` and `email` (#393). With the group
    unset (outside Production), that endpoint answers 500 with no body and logs a Warning naming
    `Messages`.
  - `Delivery__Twilio__AccountSid` (`AC` then 32 hexadecimal digits), `Delivery__Twilio__ApiKeySid`
    (`SK` then 32), `Delivery__Twilio__ApiKeySecret`, a secret, and `Delivery__Twilio__SenderId`, the
    registered alphanumeric sender ID (1 to 11 ASCII letters, digits and spaces, at least one letter).
  - `Delivery__Resend__ApiKey`, a secret, and `Delivery__Resend__From`, an address of the verified
    domain, with or without a display name (`SaaS BTP <codes@...>`).
  - Optional, in every environment, and no part of their group (ADR-ARCH-075, #265): the secrets that
    verify the providers' delivery status callbacks, `POST /delivery-statuses/sms` and
    `POST /delivery-statuses/email`, anonymous and absent from the OpenAPI document.
    `Delivery__Twilio__AuthToken` is the Twilio account's primary Auth Token, used for nothing else; with
    it and the `Messages` group set, each SMS names `<Messages__IdentityOrigin>/delivery-statuses/sms` as
    its `StatusCallback`. `Delivery__Resend__WebhookSecret` is the signing secret (`whsec_...`) of the
    Resend webhook the maintainer creates on `<origin>/delivery-statuses/email` with the `email.` events,
    never the API key. Unset, an endpoint refuses every callback (403), records nothing and logs a Warning
    naming the setting; the host still starts. A value of the wrong form refuses the start, naming the
    setting. Promoting a secondary Auth Token in Twilio's Console needs the setting updated and the host
    restarted, and the callbacks between are refused. Both values are the maintainer's to set, in the
    `saas-btp-identity` Doppler project and in Bitwarden.

  In Production each group is required: the host refuses to start without it. Elsewhere a group is
  all or nothing: partly set, or with a value of the wrong form, it refuses the start; entirely unset,
  the host starts, every send that needs it fails as not configured, with a warning, and outside
  Development `/health/ready` reports `Degraded`, which is still HTTP 200 (staging runs without Twilio
  until the sender ID is registered). The host starts with none of them when it generates its OpenAPI
  document. The module reads the environment from the configuration's `environment` key; the host
  refuses to start when that key, set by an application source such as an unprefixed `ENVIRONMENT`
  variable, names an environment other than its own.
- The identity host does not register the Identity module at all while it generates its OpenAPI
  document (ADR-ARCH-057 decision 9, `Program.cs`): an endpoint takes a module service with
  `[FromServices]`, or through a parameter object, so that the document does not read it as the body.
  Either one is bound before the endpoint's delegate runs, outside its exception handling: a service
  that cannot be resolved there is answered by the framework, not by the endpoint. An endpoint that must
  answer such a failure with its own 500 and no body resolves the service from
  `HttpContext.RequestServices` inside its handling, as `POST /api/v1/sign-in/codes` does (#395).
- With `ConnectionStrings__SaasBtp` set, the identity host runs its scheduler (contract.md section 5,
  #266): every minute, the first run a minute after the start, each job in a unit of work of its own
  without a subject, a failing job logged and run again by the next run. Its jobs first revoke each
  authorization whose authorization code expired unredeemed (ADR-ARCH-059 decision 4), then, only in a
  run where that revocation did not fail, so that none is deleted unrevoked, prune OpenIddict's
  tokens and authorizations created more than 14 days ago: a token that is not valid or inactive, of an
  authorization no longer valid, or expired; an authorization not valid or ad hoc, with no token left
  (OpenIddict's selection, ADR-ARCH-053 decision 6, with the statement of ADR-ARCH-061
  decision 4), except a redeemed refresh token that has an expiration date: it is kept until it expires,
  30 days after its session's sign-in, or its authorization is no longer valid, and one with no
  expiration date goes by its status (ADR-ARCH-072, which completes ADR-ARCH-044 decision 7's "revoked
  and expired" by ADR-ARCH-053 decision 6, supersedes the latter's "redeemed" for those tokens, and
  partly supersedes ADR-ARCH-061 decision 3's "OpenIddict's selection is kept" for the token prune);
  under a lock timeout of half the database's
  `deadlock_timeout` (a Warning at its 1 ms minimum), and the expired Turnstile tokens; then they send
  the daily ceiling's alerts; `RecoveryEffects` takes the effect of each recovery whose delay has passed
  (contract.md section 5, #282), each in a unit of work of its own, so that one that fails holds back no other;
  `NoticeRetries` sends the notices (#275) a change did not send or that
  failed, a recovery's until it ends and any other for 24 hours, after which it gives them up;
  `NoticeAlerts` e-mails the operator each notice given up and each UTC day above 200 SMS notices
  (ADR-ARCH-066), as the daily ceiling's alerts are sent; then they prune the past days' counts once none
  of their alerts is due; last, five jobs erase what no longer serves (ADR-ARCH-079, #406): the code
  challenges, the recovery waits, then, once `RecordRetention` has deleted the disputes, the assisted requests and
  the finished assisted recoveries' records past their 2 years, 1,000 of each kind a pass, which the database's delete
  policies alone admit (ADR-ARCH-081, #288), the notices with their sends, secrets and statuses, a disputed notice kept, the delivery statuses
  tied to no notice, and the factor proofs, factor failures and ended recoveries of the accounts, each batch
  `skip locked`, a row in use left to a later run. A job is
  added in the module with `AddScheduledJob`; one that calls a service outside the database, such as the
  alerts, with `AddScheduledCall`, which claims in a unit of work, calls with none open, and records in
  a new one, so that no row stays locked while a provider answers; one whose items are each a unit of
  work of their own, such as `RecoveryEffects`, with `AddScheduledBatch`. The scheduler is never registered while the
  OpenAPI document is generated.
- The limits on code requests (ADR-ARCH-055 decisions 4 and 5, #269): 100 code requests an hour per
  client address, in the host's memory, and a daily ceiling per route, counted per UTC day in
  `identity.daily_code_counts` and reset at midnight UTC. `CodeCeilings__Sms` (200 when unset) and
  `CodeCeilings__Email` (1000 when unset) are settings, not secrets, each a positive whole number,
  checked when the host starts; changing one is a spending decision of the maintainer. When a route's
  count reaches 50 % and 100 % of its ceiling, the request that reaches it logs a diagnostic Warning
  (which may repeat after a rollback; it is not the alert), and the scheduler e-mails the operator at `Messages__OperatorEmail` through Resend, at least once, under an
  `Idempotency-Key` of the route, the day, the threshold and the digest of the exact payload
  (ADR-ARCH-062); with Resend or that address unset (outside Production), each run with an alert due
  logs a Warning naming the setting and the alert stays due.
- `ClientAddress__KnownProxy`: the one IP address of the reverse proxy in front of the identity host,
  Traefik, not a secret (ADR-ARCH-084). The Forwarded Headers Middleware, first in the pipeline, reads
  `X-Forwarded-For` and `X-Forwarded-Proto` from that address only, their last value only, and from no
  other peer, the web application's server included: that server proves the browser's address instead
  (below). Behind the Cloudflare
  Tunnel, the first's value is the visitor's address as Cloudflare's edge wrote it: Traefik appends
  nothing. The host gives the middleware the text after the header's last comma only, without reading
  quotes (ADR-ARCH-086 decision 3). A last value that is not an address leaves the proxy's address, and the
  scheme unread; an empty one leaves the proxy's address only.
  `X-Forwarded-Proto` gives the request's scheme: outside Development, OpenIddict refuses with 400 a
  request the proxy did not receive over HTTPS, one without the header and one from any other peer
  (ADR-ARCH-085 decision 9). The proxy's address must be stable: through a proxy at another
  address every request counts against that address. Unset, no forwarded header is read: the host refuses to start outside
  Development, and in every environment with a value that is not one IP address, naming the setting and
  never its value. Never set `ASPNETCORE_FORWARDEDHEADERS_ENABLED`, `DOTNET_FORWARDEDHEADERS_ENABLED`
  or `ForwardedHeaders_Enabled`: each trusts every peer, and the host refuses to start with any of them
  true. None of these is read while the OpenAPI document is generated.
- The browser's address on the requests of the web application's server (ADR-ARCH-086 decision 1,
  `ClientAddressProof`): every request with a token of a `saasbtp-web` session needs one
  `X-SaasBtp-Client-Address`, a JWT of 60 seconds the BFF signs with its key, checked with
  `Identity__WebClient__PublicKey` and bound to the access token by `ath`. Its address is then the
  request's, for the limits and Siteverify. Missing or refused, the answer is a bare 401 and the log has the
  reason, never a value; without the public key, every web session is refused. The header is ignored for any
  other client and on anonymous endpoints. A test that calls a person endpoint as the web client adds it
  (`TestClientKeys.AddressProof`, `Bench.Behind`).
- `Delivery__Twilio__BaseAddress` and `Delivery__Resend__BaseAddress` are for tests only: honoured in
  Development as an `http` or `https` origin on a loopback host, where a test runs `ProviderStub`
  (`apps/api/tests/SaasBtp.Testing`). Outside Development, either one set refuses the start; the
  providers' addresses are constants of the adapters.
- `SaasBtp.Identity.Adapters.IntegrationTests` calls Cloudflare's real Siteverify with its test secret
  keys (ADR-ARCH-055 decision 8): the tests need outbound HTTPS to `challenges.cloudflare.com`, and fail,
  never skip or pass, when it is unreachable.

## Migrate

```bash
export ConnectionStrings__Migrations="Host=127.0.0.1;Port=5432;Database=postgres;Username=saasbtp_migrator;Password=$SAASBTP_MIGRATOR_PASSWORD"
dotnet run --project apps/api/database/SaasBtp.Migrations -- --exclude 0004__access__create_access_token_hook.sql
```

- The compose PostgreSQL has no Supabase Auth role, so the step excludes, as every
  Testcontainers run does, the auth-coupled scripts listed in
  `apps/api/tests/SaasBtp.Testing/AuthCoupledScripts.cs`; a deployment excludes none.
- The runner connects as `saasbtp_migrator`, which owns the schema (ADR-ARCH-027). The scripts
  grant to `saasbtp_api` and `saasbtp_identity`, so they fail on a database without the roles of
  `roles.sql`. A compose volume created before `saasbtp_identity` was added to `roles.sql` lacks
  that role, and the step fails at the first `identity` script: recreate the volume once
  (`docker compose -f infra/docker/compose.dev.yml down --volumes`, then `up -d`).
- The runner exits with a non-zero code on any failure, a missing connection string
  included. It never creates the database and never prints its connection string.
- Scripts go in `apps/api/database/SaasBtp.Migrations/Scripts/`. Their naming, their order
  and the rules they follow are ADR-ARCH-019.

## Container images

```bash
scripts/ci/docker-lock.sh docker build --platform linux/amd64 -f apps/api/src/hosts/SaasBtp.Api/Dockerfile -t saas-btp-api:local .
scripts/ci/docker-lock.sh docker build --platform linux/amd64 -f apps/api/database/SaasBtp.Migrations/Dockerfile -t saas-btp-migrator:local .
scripts/ci/docker-lock.sh docker build --platform linux/amd64 -f apps/api/src/hosts/SaasBtp.Identity/Dockerfile -t saas-btp-identity:local .
```

- A local build runs behind `scripts/ci/docker-lock.sh`, as `scripts/ci/test-api.sh` does: one
  Docker workload at a time on the machine, since concurrent ones lost test containers (issue
  #442). The lock is waited for, not skipped.

- How the images are built is ADR-ARCH-022; where they are published, tagged, promoted,
  verified and delivered to staging, ADR-ARCH-030; how the runner is sequenced before the
  API, ADR-ARCH-024; how secrets reach them, ADR-ARCH-025. ADR-ARCH-065 extends ADR-ARCH-022,
  ADR-ARCH-030 and ADR-ARCH-039 to the identity host image, which is built, checked, attested
  and published with them; ADR-ARCH-085 decides its deployment to staging.
- The build context is the repository root. The root `.dockerignore` is an allow-list: a file
  or a project a Dockerfile needs must be let back in there, or the build does not see it. A module's
  Pages project is such a project (ADR-ARCH-071).
- Base images are pinned by digest. The SDK image digest is written in the three Dockerfiles,
  the aspnet image digest in the API's and the identity host's: bump each in all of them at
  once. A digest bump that moves `sdk:10.0-noble` to another feature band moves the
  `global.json` pin in the same pull request, and the reverse (ADR-ARCH-022). Read
  the SDK an image ships with `docker run --rm <sdk image@digest> dotnet --version`.
- Every image runs as the non-root user `app`, whose id the base images export as `APP_UID`.
  Never add a secret to a Dockerfile, a build argument or the build context. The `.dockerignore`
  keeps certificate and key files (`*.pfx`, `*.p12`, `*.pem`, `*.key`, `*.crt`, `*.cer`) of the
  identity host's projects out of the context: its certificates reach it at run time only.
- The API and the identity host listen on port 8080, set through `ASPNETCORE_HTTP_PORTS` only:
  never give either container `URLS`, another `HTTP_PORTS` or a `Kestrel__Endpoints__*`
  setting, bare or prefixed, nor a `--urls` argument (ADR-ARCH-039, ADR-ARCH-065).
- The API image installs no package and carries neither `curl` nor `wget`. Its `HEALTHCHECK` runs
  `apps/api/src/hosts/SaasBtp.Api.HealthProbe`, which requests `/health/ready` (the database
  readiness check) on 127.0.0.1, waits 4 s at most, longer than the API's own 3 s database
  check (which does not always end on time), and exits 0 on a 2xx, 1 otherwise, every 5 s
  with a 5 s timeout, 10 retries and a 5 s start period: the endpoint and the timing of the
  check Coolify ran with `curl` before ADR-ARCH-039. A container with no reachable database is
  therefore unhealthy. The probe also reports any of the settings above as unhealthy, naming
  it (an empty `URLS` excepted: the host ignores it).
  Coolify does not read the image's `HEALTHCHECK` for a Docker Image application: its dashboard
  Healthcheck stays enabled, type CMD, command `dotnet /probe/SaasBtp.Api.HealthProbe.dll`, with
  the Dockerfile's interval, timeout, retries and start period (5 s, 5 s, 10, 5 s). Before a
  manual rollback to an image built before ADR-ARCH-039, which has no probe, switch it to HTTP;
  switch it back to CMD right after.
- The identity host image is built as the API's (ADR-ARCH-065): the same base images, nothing
  installed, and the same probe, unchanged, in `/probe`, with the same `HEALTHCHECK`. Its
  `/health/ready` runs the database check (3 s) and checks that wait on nothing (field client,
  web client when its settings are set, server keys, delivery settings): the probe's 4 s cover the whole request, so a failing check
  ends with the host's 503 or the probe's own timeout, both unhealthy. The Coolify check
  of its application is the API's, above (ADR-ARCH-085 decision 10).
- The runner image is chiseled: no shell. Without `GSS Encryption Mode=Disable` in its
  connection string, it prints that `libgssapi_krb5.so.2` cannot be loaded, then connects
  normally; Npgsql documents the message as harmless.
- Images are published by `.github/workflows/publish-api-images.yml`: the API, the runner and
  the identity host's, the last only for a commit whose history holds its Dockerfile (an older
  commit's identity entry ends with a notice; a commit that lost the Dockerfile fails). The
  workflow is the one `.github/workflows/deliver-api-staging.yml` calls once `CI API` passes on
  a push to `main`, before deploying the commit to staging with
  `.github/workflows/deploy-api-staging.yml`, which runs the runner and deploys the API, and
  `.github/workflows/deploy-identity-staging.yml`, which runs the runner and deploys the identity
  host, then, once both have succeeded, `.github/workflows/deploy-web-staging.yml`, which deploys the web
  application (ADR-ARCH-087); a failed image, the identity host's included, leaves the commit undeployed. Each can also be
  dispatched by hand from `main` with the full SHA of a commit on `main`. The
  publish workflow never overwrites an existing tag: an image already published from the same
  commit is reported, not pushed again, so a run where one image failed is completed by
  dispatching it again. A deployment refuses a digest without a valid attestation; an
  automatic one also refuses a commit older than the one staging runs, while a manual one
  (rollback) does not.
- The identity host's deployment (ADR-ARCH-085) stops the running container before it starts the new
  one, so the host is down meanwhile, and after a failure until the next deployment. An automatic one
  leaves the host as it is when no commit since the one it runs touched what makes its image; deploy by
  hand after changing a setting. Never deploy an identity host image older than ADR-ARCH-085's commit:
  it reports itself healthy and refuses every request behind the proxy.

## Tests

- How test projects are named is ADR-ARCH-020; where they live is ADR-ARCH-020,
  ADR-ARCH-034 for a module's tests and ADR-ARCH-035 for a library's; their conventions are
  ADR-ARCH-021.
- `apps/api/tests/PostgresImage.cs` is the one definition of the PostgreSQL the tests
  start: image, locale provider and locale, matching the Supabase project. It is linked
  into each test project that starts PostgreSQL itself, and into `SaasBtp.Testing`. A module's integration tests get it only through `SaasBtp.Testing`,
  which also applies `roles.sql` and runs the runner as `saasbtp_migrator` (ADR-ARCH-034 §6).
  `infra/docker/compose.dev.yml` repeats its values, and a test fails when the two differ.
