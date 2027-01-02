# Web application - Next.js

Conventions specific to `apps/web`. Repository-wide rules are in the root `CLAUDE.md`. The
application's surface and its server are ADR-ARCH-059 (decisions 1, 3, 6, 11); its UI kit, theme and
field interface rules are ADR-ARCH-063.

Run every command from the repository root.

## Every page meets the web requirements

Read `.claude-context/context/architecture/conventions/web.md` before planning a change of a page: security, speed,
robustness, accessibility, and how each is proved. The plan answers the rules that need care; the pull request holds its
table "Web requirements".

## Every screen follows the field interface rules

Read `design/field-interface-rules.md` before writing or changing a screen. The pages after signing in follow shadcn/ui's
sizes and WCAG 2.2 AA instead of some of them (ADR-ARCH-093). Each rule names the
check that enforces it; the rules no tool checks are verified on the pull request's screenshots.

## Code organization

ADR-ARCH-070 decides where each file goes, what it may import and the patterns; read it before adding
a screen.

| Folder | Holds | May import |
|---|---|---|
| `src/app/` | Routes only: Next.js's routing and metadata files, and `globals.css`. A page composes features; it reads no data itself, `generateMetadata` excepted | `app` without its `route.ts` files, `features`, `components`, `lib`, `server/data` |
| `src/app/**/route.ts` | Route Handlers | `server`, `lib` |
| `src/features/<feature>/` | The components of one business process's screens, named by its slug (`docs/business-processes/BP-XXX-<slug>/`), flat | its own folder, `components`, `lib`, `server/data`; never another feature |
| `src/components/` | Shared interface: `ui/` (shadcn/ui), `hooks/` | `components`, `lib` |
| `src/lib/` | Values and functions for both sides, with no React | `lib` |
| `src/server/` | Server-only code; `data/<feature>.ts` is the data access layer, the only part a screen imports | `server`, `lib`, the generated clients |
| `src/proxy.ts`, `src/instrumentation.ts` | Next.js's root files | `server`, `lib` |
| `tests/<area>/`, `e2e/` | Unit tests by area of `src/`; screen and built-server tests | anything but the generated clients |

- `import-boundaries.mjs` holds the last column; the lint fails on an import that crosses it, and
  `tests/architecture/` on a file outside these folders. Write a module specifier as a plain string,
  in the tests too: any other form is refused. A comment in a file disables no ESLint rule: write an
  exception in `eslint.config.mjs`.
- Read in an `async` Server Component under `<Suspense>`, through `src/server/data/`. A data function
  that reads for a person reads the session itself, on every call, and returns only what the screen
  shows.
- Change state from a Client Component, through the BFF's Route Handlers, in a transition, then
  `router.refresh()`. Return expected failures as values; throw the others to `error.tsx`.
- Files in kebab-case; `@/` from one folder of the table to another, a relative path within one; no
  `index` file that only re-exports.
- `dependencies` holds what `src/` imports and what `next start` runs, `devDependencies` the rest. The
  root `.pnpmfile.mjs` keeps Playwright out of the production install.

## Build and test

```bash
pnpm install --frozen-lockfile
pnpm --filter @saas-btp/web run lint
pnpm --filter @saas-btp/web run typecheck
pnpm --filter @saas-btp/web run test
scripts/ci/check-web-theme.sh
pnpm --filter @saas-btp/web run build
pnpm --filter @saas-btp/web exec playwright install --with-deps chromium
pnpm --filter @saas-btp/web exec playwright test --project=light <the files of the next section>
```

- `.github/workflows/ci-web.yml` runs these commands, but the last: it runs every screen test, in four parallel parts
  (`--shard`). Keep the two in step. A screen test imports `test` from `e2e/test.ts`, which gives its browser an address.
- Never run the whole screen suite on a computer: the pull request's CI runs it, and its check `web-check` tells the result.
- `typecheck` runs `next typegen` first: on a fresh checkout the route types do not exist yet.
- `test` runs the unit tests, `tests/**` (Vitest): the theme's contrast and single source, the
  hard-coded colours, the server's configuration and clients, and the BFF's session store, cookie,
  CSRF header and forwarding (`tests/server/session-store.test.ts`, `session-cookie.test.ts`,
  `csrf.test.ts`, `forward.test.ts`), its sign-in, its calls to the token endpoint and its refreshes
  (`sign-in.test.ts`, `token-endpoint.test.ts`, `refresh.test.ts`), a founding's routes,
  its opening and its outcome (`founding.test.ts`, whose API is `tests/support/fake-founding-references.mjs`, the
  screen tests' stub too), and the browser's address, its proof
  and the limit on sign-ins (`browser-address.test.ts`, `client-address-proof.test.ts`,
  `sign-in-starts.test.ts`). A test that calls a Route Handler needing the address runs it in
  `fromConnection` (`tests/support/connection.ts`).
- `tests/support/client-address-proof.json` is a proof this application's code made, which the identity
  host's suite checks too. After a change to the proof, make it again with
  `UPDATE_CLIENT_ADDRESS_PROOF=1` on `client-address-proof.test.ts`, and run both suites.
- The sign-in is proved against a fake identity host, `tests/support/fake-identity-host.mjs`, which
  the unit tests use as `fetch` and the screen tests over HTTP. It checks the client assertion, PKCE,
  the scopes and the redirect URI, and by default ends a session whose refresh token is used twice.
  The key pair is made by each run, never committed.
- A test never strips or parses HTML with a regular expression, which CodeQL refuses: it reads the DOM
  (`textContent`, a Playwright locator).
- The screen tests, `e2e/**` (Playwright), run against the built application: run
  `build` first. Playwright starts `next start` on port 3100, and a stub of the API and the identity host
  (`e2e/stub-api.mjs`) on port 4010, the identity host under the name `localhost` so that it is
  another site than the application's `127.0.0.1`, and the tests write a screenshot of each screen in each theme
  they run in to `test-results/screens/`.
- Every test runs in light; in dark, only those tagged `{ tag: "@dark" }`. Tag a test that checks or photographs what the
  theme changes: a colour, a contrast, a focus indicator, the choice of the appearance. `ruleDefects` and `axeDefects` fail in
  a test without the tag. A few journeys from end to end have it too; no other test needs it.
- The stub's `person` (`e2e/stub-api.mjs`, PEOPLE) is who signs in next, with the companies the API lets
  them see; each session keeps its own. `e2e/company.spec.ts` shows the first page in each state: add there
  a state the page gains. The account's actions are in the account's menu, wherever the layout puts it: open it with
  `openAccount`, act with `choose` (`e2e/checks.ts`). Check a page with its menus closed, then each menu.
- `e2e/addresses.spec.ts` opens each address, with its company or another's. The identifiers of the stub's companies are made by
  `tests/support/fake-identifiers.mjs`; a test writes an address with `at` (`e2e/checks.ts`).
- `e2e/menu.spec.ts` reads the menu's list: a new entry is covered by it. `e2e/tab-return.spec.ts` proves that a
  former person's names are never shown, with two tabs and two persons; one of its tests starts a Chromium with its
  back-forward cache on. `e2e/founding.spec.ts` holds the founding page: its scenarios by their identifiers, its states, the
  design's values, and where the names typed must not be.
- `e2e/page-weight.spec.ts` weighs the scripts, styles and fonts of three pages against `e2e/page-weight-ceilings.json`, and
  fails above one. Raise a ceiling in that file only, with the reason in the pull request. To weigh a change by hand, which
  builds the application and needs Chromium as the screen tests do:

  ```bash
  { git diff --no-renames --name-only main; git ls-files --others --exclude-standard; } | node apps/web/scripts/measure.mjs
  ```

  It reads the changed paths, one per line, and prints one line `measure: {...}` per value, or `measure: no-page` when none
  can change a page. It exits 0 under the ceilings, 1 above one, and 2 when the measure could not be made or no path came.
  The agents' tooling reads these lines: keep their form (`scripts/page-weight.mjs`).
- `e2e/identity-pages.spec.ts` applies the same rules to the identity host's pages, from the files of
  `e2e/identity-pages/`. Never edit those by hand: a test of `apps/api` writes them (`apps/api/CLAUDE.md`,
  ADR-ARCH-091).
- `e2e/hosts-alike.spec.ts` compares the layout of the two hosts, and tries both with a finger, on a phone and
  on a wide touch screen, and without their fonts. A page of the identity host is opened as that host serves
  it, policy included, by `openIdentityPage` (`e2e/identity-host.ts`).
- Chromium needs system libraries; `--with-deps` installs them with `sudo`. Without `sudo`, run the
  screen tests in Playwright's image, at the version of `@playwright/test`. The stub and `next start`
  run inside the container, so it needs no host network:

  ```bash
  docker run --rm -v "$PWD:$PWD" -w "$PWD/apps/web" -u "$(id -u):$(id -g)" -e HOME=/tmp \
    mcr.microsoft.com/playwright:v1.65.2-noble bash -c 'PATH=$PWD/node_modules/.bin:$PATH playwright test'
  ```

- `scripts/ci/check-web-theme.sh` compares `apps/web` with the git index: stage your changes first.

## Which screen tests to run before the pull request

In light, the files of `e2e/` that the change reaches, and no others. After a correction, those that the correction reaches.

1. The test files changed, and those that import a changed file of `e2e/`, `tests/support/` or `src/`, which this lists:
   `pnpm --filter @saas-btp/web exec playwright test --project=light --only-changed=origin/main --list`. When
   `e2e/checks.ts`, `e2e/rules.ts` or `e2e/stub-api.mjs` changed, keep the files whose tests use what changed in it.
2. The files that open what the change draws or answers, which Playwright cannot know since the tests read the built application:

   | Changed, or imported by a file that changed | Files of `e2e/` |
   |---|---|
   | A page, a layout or an address of `src/app/`, `src/lib/company-address.ts` | `addresses`, and the page's own file |
   | The menu and the header: `src/components/menu-entries.ts`, `app-sidebar.tsx`, `company-place.tsx`, `site-header.tsx` | `menu`, `addresses` |
   | `src/features/found-company/`: the founding, its routes | `founding`, `arrival`; its server, `bff` too |
   | `src/features/found-company/`: the company's pages and its menu | `company`, `arrival`, `addresses`, `menu` |
   | `src/features/access-platform/`, `src/server/bff/sign-*.ts`, `src/server/session/` | `sign-in`, `sign-out`, `company` |
   | Names read again on a return: `fresh-names.tsx`, `guarded-read.ts`, `use-return.ts`, `kept-place.tsx`, `shown-*.tsx` | `tab-return` |
   | `e2e/identity-pages/`, written by a test of `apps/api` | `identity-pages`, `hosts-alike` |
   | `src/proxy.ts`, `src/server/browser-address.ts`, the rest of `src/server/bff/` | `bff`, `browser-address`, `sign-in-limit`, `sign-in` |

3. Wider when the change is shared, `src/components/ui/`, `src/app/layout.tsx`, `globals.css`, the fonts, `next.config.ts` or a
   dependency: also every test of the appearance, `--grep @dark`. When the theme's values changed, run these in both projects.

Say in the pull request which files ran and why these. What is red on the pull request alone is corrected before the merge.

## Run

```bash
pnpm --filter @saas-btp/web run preview [person] [--dev]
```

- This command is the way to see a page signed in on a computer. It builds the application, starts it with the screen
  tests' stub and what stands for the reverse proxy, and says the address to open. « Se connecter » signs in `person`, one of
  the stub's (`e2e/stub-api.mjs`, PEOPLE): without one, a person with three companies; an unknown name lists them all.
  Ctrl+C stops everything. `--dev` serves it with `next dev`: a change in the code is seen at once.
- It listens on 127.0.0.1 only, on the ports 3210, 3211 and 4020, and builds into `.next-preview`, never `.next`
  (`next.config.ts`, `WEB_PREVIEW`): it runs beside the screen tests, in the same clone too.
- It is `scripts/preview.mjs`; what it and `playwright.config.ts` both give to the application and the stub is in
  `scripts/local-hosts.mjs` only. It opens no `.env` file (`scripts/hide-env-files.mjs`), and is not in the image.
- The server reads `API_BASE_URL`, `IDENTITY_BASE_URL` and `SESSION_DATABASE_PATH`
  (`src/server/config.ts`) where it runs: from the command above, or the deployment's environment in
  staging and production. `SESSION_DATABASE_PATH` is the absolute path of the BFF's SQLite session
  file (ADR-ARCH-064), its directory created at first use; `.env.example` gives a local one. None is
  a secret. A server started without one logs the variable and answers every request with a 500.
- Signing in, refreshing a session and calling the identity host need three more settings, read when
  first used (`readSignInConfig`, `readKnownProxy`, `src/server/config.ts`): without them the server
  starts and serves the rest, logs the variable's name, and answers those requests with a 500.
  - `WEB_BASE_URL`: the web application's own public origin. The one redirect URI is
    `<WEB_BASE_URL>/bff/sign-in/callback`, never built from a request's Host.
  - `WEB_KNOWN_PROXY`, not a secret: the one IP address of the reverse proxy in front of this server, from
    which alone `X-Forwarded-For` is read (ADR-ARCH-086 decision 1). Forwarding to the identity host and
    starting a sign-in need it. `next dev` alone does without it, and takes the socket's address. The proxy's
    address must be fixed: from any other peer, those requests are answered 503.
  - `IDENTITY_CLIENT_PRIVATE_KEY`, a secret: the private key of `saasbtp-web`, one unencrypted PEM
    block of an ECDSA key on P-256, given with its line breaks. `.env.example` gives the command that
    makes a local one. A refused value is never logged nor answered.
- They match the identity host's settings exactly (`apps/api/CLAUDE.md`, "Run"): the redirect URI is
  `Identity__WebClient__RedirectUri`, the key is the private half of `Identity__WebClient__PublicKey`,
  and `IDENTITY_BASE_URL` is the origin of the host's issuer, `Messages__IdentityOrigin`, which is the
  assertion's audience. The identity host accepts an `https` redirect URI only, so a local server over
  `http` cannot sign in with it: the local proof is the tests' fake identity host.
- If the BFF's private key is compromised, rotate it: set the new public key in
  `Identity__WebClient__PublicKey`, restart the identity host, and switch `IDENTITY_CLIENT_PRIVATE_KEY`
  at the same time. The identity host keeps one key for `saasbtp-web`, so from its restart it refuses
  every assertion the former key signs, for a sign-in and for a refresh. Sessions are kept: a refused
  assertion ends none. Removing the identity host's settings instead does not cut the former key off,
  since the client's row stays in its store.
- Never prefix a server variable with `NEXT_PUBLIC_`: Next.js would inline it into the browser's
  bundle.

## Container image

```bash
scripts/ci/docker-lock.sh docker build --platform linux/amd64 -f apps/web/Dockerfile -t saas-btp-web:local .
```

- A local build runs behind `scripts/ci/docker-lock.sh`: one Docker workload at a time on the
  machine (issue #442).

- The image, its health check and its publication are ADR-ARCH-068's. `ci-api-images.yml` builds,
  checks and starts it on every pull request; `publish-api-images.yml` publishes it.
- Its deployment to staging is ADR-ARCH-087's. `deliver-api-staging.yml` calls
  `.github/workflows/deploy-web-staging.yml` on every push to `main`, once the API and the identity host are
  deployed; dispatch it by hand from `main` with a full SHA for a rollback, or when one of those two failed. It
  replaces the container by a rolling update, and refuses a commit older than the one that added the workflow, so
  never rename that file without reading decision 4.
- On staging the settings above come from the Doppler config `saas-btp-web` / `stg`, each through a variable of the
  Coolify application that refers to it: a key added in Doppler needs its variable. A changed value applies at the
  next deployment or restart. Coolify's health check stays on, type CMD, `node /app/apps/web/healthcheck.mjs`: the
  deployment refuses to run without it.
- The session file is on the Volume Mount `/var/lib/saas-btp-web`, at `/var/lib/saas-btp-web/sessions.db`. Never
  give the application a host port, a fixed container name or a second server, and never let Coolify's cleanup
  delete unused volumes. Coolify's disk usage alert of the server is what watches the volume (decision 7).
- `/.well-known/assetlinks.json` (`src/app/.well-known/assetlinks.json/route.ts`, `e2e/asset-links.spec.ts`)
  is what Android reads to verify the field application's App Link (ADR-ARCH-088): a direct 200 in JSON.
  A new signing certificate or a production package is added there, and deployed before the build that
  needs it. Never add a page at `/field/sign-in/return`, the field application's own address.
- Every answer carries `X-Robots-Tag: noindex` (`next.config.ts`, `e2e/indexing.spec.ts`, decision 6).
- It runs `next start` on the production dependencies only: a package the server needs at run time
  goes in `dependencies`, or the container does not start.
- The build context is the repository root, and the root `.dockerignore` is an allow-list: a new
  file or directory at the root of `apps/web` that the build or the server reads, such as `public/`,
  is added there and to the Dockerfile.
- The base image's digest is written once, at the top of the Dockerfile. Its Node.js is 24.15 or
  later (ADR-ARCH-064), or the build fails.
- The health check runs `healthcheck.mjs`, which requests `GET /health/ready`
  (`src/server/health.ts`): 200 when the session store opens, can be read and is not read-only, 503
  when not, and 500, as every request, when a setting is missing. It does not see a volume that is
  full (ADR-ARCH-068 decision 3), and never calls the API or the identity host.
  Both the server and the probe read the port from `PORT`, 3000 in the image: never add `--port` to
  the command.
- Never add a secret to the Dockerfile, a build argument or the build context: the settings above
  reach the container at run time.
- `next build` writes keys it generates in `.next`, so in the image, and one of them lets a request
  skip `src/proxy.ts`: never make a check there that the route does not make again. Before using
  Draft Mode, preview data, the Pages Router or Server Functions, read ADR-ARCH-068 decision 2.

## The server and the browser

- The browser calls the web application's server only, never the API or the identity host
  (ADR-ARCH-059 decision 3). The generated clients, `@saas-btp/api-client` and
  `@saas-btp/identity-client`, are imported from `src/server/` only: ESLint refuses them elsewhere,
  and `server-only` fails the build if a client component imports a module of `src/server/`.
- Turbopack transpiles the client packages' TypeScript source itself: no `transpilePackages`.

## The BFF and its session

The web application's server is the BFF of ADR-ARCH-059 decision 6. Its session store, cookie,
CSRF header and forwarding are ADR-ARCH-064's.

- A person's tokens stay on the server, in a session of the store (`src/server/session/`): one
  SQLite file through Node.js's `node:sqlite`, at `SESSION_DATABASE_PATH`, an absolute path whose
  directory is created at first use. The server reads it from its environment as it reads the base
  URLs (`src/server/config.ts`, `.env.example`), and refuses to serve without it; it is not a
  secret. Staging and production put it on the deployment's volume, so
  sessions survive a restart and are shared during a rolling update. A change to its table stays
  readable and writable by the previous release: additive only.
- The browser holds only the session's identifier, in the cookie `__Host-Http-session`
  (`src/server/session/cookie.ts`). Never put a token, or anything from the session but its
  identifier, in a cookie, a page or an answer. One exception (ADR-ARCH-090 point 2): a founding page holds
  the `author`, a digest of the account's identifier, which `GET /bff/founding/author` answers. Never the
  identifier itself.
- Every request whose method is not GET, HEAD or OPTIONS carries `X-CSRF: 1`, or `src/proxy.ts`
  refuses it with a 403 before any route runs. A state-changing Route Handler checks it again
  (`csrfRefusal`, `src/server/bff/csrf.ts`). Server Functions and form actions send no such header,
  so they are refused by design: change state through the BFF's Route Handlers, with the header.
- The browser reaches the API and the identity host only through `/bff/api/<path>` and
  `/bff/identity/<path>`, forwarded to each host's `/api/v1/<path>` by `src/server/bff/forward.ts`
  (so `API_BASE_URL` and `IDENTITY_BASE_URL` are each the host's origin alone, with no path),
  with the session's token for that host and nothing of the browser's but `Content-Type` and
  `Accept`. A body of 10 MiB or more is refused 413: past that size the proxy passes it on cut short.
  Its answer is JSON only, checked for the session's tokens; anything else is a 502.
- The identity host's `sign-in` paths are refused (`REFUSED_IDENTITY_PATHS`): they carry no session, so
  the host would count them under this server's address. So are the API's `POST organizations` and
  `POST founding-references` (`REFUSED_API_POSTS`): a founding goes through its own routes only.
- A founding is `POST /bff/founding` (`src/server/bff/founding.ts`, ADR-ARCH-090 point 6): the body, the
  session, then the `author`, a 412 when it is not the session's. It always refreshes, by
  `refreshForFounding`, and sends only the token that refresh gave: 5 s for the lease, 30 s since the
  refresh was asked, 21 s since Node.js received the request
  (`requestArrivedAt`, `src/server/browser-address.ts`), 10 s for the API. Past one of the first three, 503 and nothing
  sent; the API's 401 is logged and answered 503. Never fall back to the token held, nor await anything
  between the check of the time and the sending.
- That route ends within 31 s of the request's arrival. Each of its calls to the store is given what is left
  (`storeWaitMs`), asked again just before the call: give it to any call you add there. The tokens of an answered
  refresh are written even when it is too late to send. A body that is not whole by then has its connection closed
  in `browser-address.ts`, since Next.js starts no Route Handler before the body is whole.
- Before its form, a founding page asks `GET /bff/founding/author`, then `POST /bff/founding/opening` with that
  `author`, the companies the person was `shown` and, only after a 409, the reference it `follows`
  (`src/server/bff/founding-opening.ts`). The answer is either `organizations`, those not shown yet, or the
  `reference` with the `author`; any failure has no body, so no form. `GET /bff/founding/{reference}?author=` reads
  what came of a founding: 200 the company, 404 none yet, which is no proof (ADR-ARCH-090 point 5), 502 or 503 not
  read. Both answer 412 for another author and 401 when the session is over, found nothing, use `freshSession`, and
  give only the fields they checked.
- Every request to the identity host's `/api/v1` carries the browser's address in a signed proof,
  `X-SaasBtp-Client-Address` (`src/server/bff/client-address-proof.ts`, ADR-ARCH-086 decision 1); the host
  refuses a web session without it. `browserAddress()` (`src/server/browser-address.ts`) is the only way to
  read that address: never `request.headers`, which Next.js rewrites. Unknown, nothing is sent to the
  identity host: a forward is a 503, a sign-out goes on here, `unconfirmed`.
- One address starts 200 sign-ins at once, then one every 18 seconds; past it, `POST /bff/sign-in` is a 429
  with `Retry-After`. At most 20,000 transactions are kept, the oldest going first (`startLogin`,
  `src/server/session/store.ts`, ADR-ARCH-086 decision 2). Its transaction awaits nothing.
- A person signs in through `src/server/bff/sign-in.ts`: `POST /bff/sign-in` answers the identity
  host's authorization URL, `GET /bff/sign-in/callback` exchanges the code, the page
  `/sign-in/complete` navigates by itself to `GET /bff/sign-in/complete`, which creates the session.
  Never set the session cookie at the callback, a cross-site navigation (ADR-ARCH-059 decision 6).
  What a step holds (`state`, the PKCE verifier, then the tokens) is a row of the store's `logins`
  table that serves once; the cookie `__Host-Http-login`, `SameSite=Lax`, carries its identifier only.
  The last step asked again within 5 minutes, its answer lost, gives the same session. With a login
  cookie whose rows are gone it fails, whatever session the browser holds: it may be someone else's.
- Every way to sign in is the component `SignInButton` (`src/features/access-platform/`), never a link
  to a page: without a connection it shows the text of BP-002's contract §7 and sends nothing.
- A session's tokens are refreshed by `freshSession` (`src/server/bff/refresh.ts`) only, but for a founding's
  own rule, `refreshForFounding`, beside it: one refresh at
  a time per session, under a lease in the store that the two containers of a rolling update share.
  `scope=identity` gives the identity host's token, no scope the API's. Only a refused refresh
  (`invalid_grant`) ends the session, answered 401; any other failure keeps it, answered 503 once the
  token has expired.
- A person signs out through `POST /bff/sign-out` (`src/server/bff/sign-out.ts`), never through the
  forwarded `me/sessions/current`, which would leave the BFF's session. The identity host is asked
  first, for 10 s at most; then the session is deleted and the cookies cleared, whatever it answered.
  The answer's `identityHost` is `ended` only by the host's own word (a 204, or this request's refresh
  refused), `unconfirmed` otherwise, and `none` without a session cookie. It is a 503 when the session could
  not be deleted: its former identifier still opens it, so never show it as a success.
- Ending every other session is the forwarded `DELETE /bff/identity/me/sessions/others`: the other
  devices' next refresh is refused. A 401 there may be the identity host's own, the BFF's session kept
  until its next refresh. Both actions are `SessionActions` (`src/features/access-platform/`).
- The calls to `/connect/token` are in `src/server/bff/token-endpoint.ts`, outside the generated
  clients. They follow no redirect, and log the grant, the status and the OAuth error code only.
- Unit tests of the session, the cookie, the CSRF header and the forwarding are in `tests/server/`;
  `e2e/bff.spec.ts` checks the same rules in the built server, `e2e/sign-in.spec.ts` the sign-in,
  `e2e/browser-address.spec.ts` and `e2e/sign-in-limit.spec.ts` the browser's address and the limit,
  `tests/server/sign-out.test.ts` and `e2e/sign-out.spec.ts` signing out and ending the other sessions.

## The theme and the components

- The theme's values live in `design/registry.json` only. To change one, edit the item, then run
  `pnpm --filter @saas-btp/web run theme:install` and commit both; never edit the values in
  `src/app/globals.css` by hand (`design/README.md`).
  The identity host's stylesheet holds a copy of the values, which its tests compare with the item:
  change it too (`apps/api/CLAUDE.md`, ADR-ARCH-091).
- Use the theme's tokens (`bg-primary`, `text-success-foreground`, ...), never a Tailwind palette
  colour or a literal colour value.
- Add a shadcn/ui component with shadcn's own command, never by hand. For a page after signing in, keep it as it ships:
  only the French words change, and the unit tests name the files so kept (ADR-ARCH-093). For any other page, bring it to
  the rules: its sizes stay shadcn's, and where a finger is expected (the variant `touch:`, `globals.css`) it
  answers over 48px by an `after:` box of its own, as `ui/button.tsx` does, 8px from any other, so two
  buttons are 20px apart; no text below 14px (`text-sm`), 16px in a field under 64rem; every boundary and
  focus indicator opaque (`ring-ring`, not `ring-ring/50`). The unit and screen
  tests fail otherwise.

## The layout the pages share

- The fonts the theme names are declared in `src/components/fonts/fonts.css`, from this application's own
  origin (`design/README.md`, "The fonts"). Never load one from another origin, nor through `next/font`, which
  renames it.
- There are two layouts (`src/components/page-layout.tsx`, `design/README.md`), and the founding page's own (below). A page a person crosses to sign in
  is a `PageFrame` with the statement beside the step: its form is the identity host's, from which a person
  arrives, so keep the two alike (ADR-ARCH-092). `src/lib/product.ts` holds the words both show. A page for a
  person who has a company goes in `src/app/(product)/`, whose layout gives it the product's menu (`app-sidebar.tsx`), its title in the site header (`site-header.tsx`), the account,
  and every other state (signed out, session over, no company, not read): it is rendered for that person only.
- The addresses are a closed list, ADR-ARCH-098 section 5, which `tests/architecture/routes.test.ts` holds: in English, with
  the company's identifier for a page of a company, never the name of a company, a workspace or a person. A new page is
  added to the decision's list, then to the test. `src/lib/company-address.ts` reads a company from an address and makes one.
- A page of a company is `src/app/(product)/companies/[companyId]/<page>/`: a `CompanyPage`
  (`src/features/found-company/company-page.tsx`), which awaits `params` under `<Suspense>` and asks `readCompanyAccess`,
  on each call, whether the company is the person's. No layout, menu nor proxy decides it. A company that is not theirs,
  does not exist or is malformed is one answer, `HiddenCompany`. What reads the address above such a page is under the layout's
  own `<Suspense>`, or the build fails: `next build` must show each of them as `◐`.
- The menu is one list, `src/components/menu-entries.ts`: words, icon, path and state of each entry. Any other page there is
  a route file holding an `EntryPage` for its path. The path of a company's page is its route: a link to it goes through
  `ForCompany` (`src/components/for-company.tsx`), which gives the company of the address, or else the person's only one, and
  draws nothing without one. The pages of « Réglages » are in no menu until one of them is built. Its `create`, « Nouveau chantier », is the link the site header shows on
  « Vue d'ensemble » only, once a company is known. The menu folds to its icons: an entry's `label` is then its tooltip, and what has no icon is
  not seen, so check a change of the menu open, folded and on a phone. To make a capability ready, or to hide it, change its `state`;
  the content of a ready page is the children of its `EntryPage`.
- A name the API gives is shown only from a read made since the person arrived on the page or came back to the tab,
  never from the page's own first answer; every state of the account is read again in the same way
  (`src/components/fresh-names.tsx`): `readWorkspacesForPage` returns the names with the number of their read, and a
  component asks `useIsFresh`, or `useWorkspaces` in `src/features/found-company/`. Keep its place with `KeptPlace`.
  Never pass a name from a page, and write it with `ShownText` in one: Next.js keeps former pages in the document.
  `guarded-read.ts` makes a refresh that fails try again, since Next.js would leave the page.
- The founding page is `src/app/(founding)/companies/new/` (BP-001, ADR-ARCH-090): the route joins the account
  (`founding-account.tsx`, `founding-session.tsx` in `src/features/access-platform/`) and the page (`founding-page.tsx` and
  what it imports, in `src/features/found-company/`), since a feature imports no other. The names typed are in the state of
  `FoundingPage` and in its fields, nowhere else: no `name` attribute, no storage, no address, no log. They leave with the page
  (`forget`, on `pagehide` too), once the company is founded, and as soon as a sign-out is sent. Write one with `ShownText`,
  and give a new call the page's signal, so that a late answer changes nothing. `src/lib/declared-name.ts` measures a name as
  the API does. The product seen beside the form is the product's own components (`seen-product.tsx`), never a copy.
- A status is a `StatusBadge` (a word) or a `StatusMessage` (a sentence); trying again is a `RefreshButton`.
  A new animation or transition stops under reduced motion (`motion-reduce:`).
- What the API says of the person is read as `readWorkspaces` does (`src/server/data/found-company.ts`): the
  session's token through `freshSession`, `no-store`, the answer checked, and a read that failed told apart
  from an empty one. Return names and the identifiers that an address or a list needs, checked as canonical UUIDs; never a token,
  nor an identifier the screen does not use.
- A person who has one workspace never reads « espace » or « espace de travail »: the word is for telling
  several apart.

## Next.js

- Read the guide bundled with the installed version, `apps/web/node_modules/next/dist/docs/`,
  before writing Next.js code: this version may differ from what you know.
- `next.config.ts` keeps `cacheComponents` and `partialPrefetching` as create-next-app generates
  them: a component that reads request-time data (the API, cookies, headers) calls `connection()` or
  reads them inside `<Suspense>`, or the build fails; read the bundled guides on Cache Components
  before writing a page or a Route Handler.
- `next.config.ts` turns off `agentRules` and `experimental.agentUpgrade`, so `next dev` writes no
  `AGENTS.md` here: the repository's root `AGENTS.md` holds the reviewer's instructions
  (ADR-ORG-004 section 1).
- While changing a screen, run `preview --dev` ("Run"), open the page in a browser, and read `get_errors` and
  `get_compilation_issues` through the `next-devtools` MCP server (`.mcp.json`). Check first with
  `get_project_metadata` that the server found is this clone's. It reports no type error; the commands
  of "Build and test" remain the proof.
