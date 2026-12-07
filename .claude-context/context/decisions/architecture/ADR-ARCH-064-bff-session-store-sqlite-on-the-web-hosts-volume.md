# ADR-ARCH-064 — The BFF's server-side sessions in one SQLite file on the web host's volume, through Node.js's `node:sqlite`, encrypted under each session's identifier

Status: accepted
Date: 2026-12-07
Refs: issue #315; parent #255 (BP-002); BP-002 `contract.md` §6, §8, §10; ADR-ARCH-059 decisions 3,
6, 8, 11 and 14; ADR-ARCH-044; ADR-ARCH-024; ADR-ARCH-025; issue #321.

## Context
ADR-ARCH-059 decision 6 makes the web application's server a BFF. It keeps each person's tokens in
a server-side session, and the browser holds only the session's identifier, in a cookie that is
`Secure`, `HttpOnly`, `SameSite=Strict` and named with the `__Host-Http-` prefix. Where the session
is stored "depends on the web host's deployment (one instance or several, restarts)". The sub-issue
that scaffolds the web application's BFF decides it, "in an ADR if it adds a store or a database
role", and decision 6's other properties bind the choice. This ADR is that decision. It adds a
store and no database role.

Facts the decision rests on, each read on 2026-12-07:
- [DOC] Coolify, "Rolling Updates": for "Docker Image applications, Coolify can start a replacement
  container while the current container remains running"; "Coolify starts the replacement
  container without stopping the current container"; "The old and new versions run at the same
  time"; the application must "Support parallel instances", and "Sessions and required state should
  not exist only in one container". Overlap is prevented by a published host port, a custom or
  consistent container name, a custom IP, or a pull-request preview.
- [DOC] Coolify, "Persistent Storage": "Coolify names a new volume `<resource UUID>-<name>` and uses
  that name on every deployment"; the container's own files "are deleted with it, but the volume
  and its files stay on the server"; "The volume stays until you delete it"; "Server storage is
  local to that server"; "Current multi-server applications cannot use persistent storage"; and
  "Persistent storage is not a backup".
- [DOC] Node.js v24, "SQLite": `node:sqlite` is "Stability: 1.2 - Release candidate" since
  v24.15.0, and no longer behind `--experimental-sqlite` since v22.13.0. `DatabaseSync` represents
  "a single connection to a SQLite database", and "All APIs exposed by this class execute
  synchronously". Its `timeout` option is "The busy timeout in milliseconds".
- [CODE] ADR-ARCH-024 deploys by digest as a Coolify Docker Image application, the API today and the
  web application with #321. #321's Done when requires that "The staging deployment matches the
  assumption the BFF's session store relies on (its instance count, sessions surviving a restart),
  checked on staging". So this ADR states the assumption, and #321 makes staging match it.
- [CODE] ADR-ARCH-044 sets a session of 30 days from its creation, with no inactivity timeout.
- [CODE] Staging deploys on every push to `main`.

## Decision
1. **The store: one SQLite file, through Node.js's built-in `node:sqlite`.** It is opened by each
   server process at the absolute path in `SESSION_DATABASE_PATH`, with the WAL journal and a busy
   timeout of 2 seconds. It adds no package, no database role, no service and no secret.
2. **The deployment assumption.** The web application is one Coolify application on one server,
   not Docker Swarm and not multi-server. The database file is on a Coolify Volume Mount at the
   path `SESSION_DATABASE_PATH` names. What holds under that assumption:
   - a session survives a restart and a redeployment, since the volume does;
   - during a rolling update, the old and the new container open the same file on that server, and
     each reads the sessions the other writes, since SQLite locks the file between processes on one
     host;
   - a session is lost only when the volume is deleted or the server is lost; the person then signs
     in again.

   The runtime is Node.js 24.15 or later, where `node:sqlite` is a release candidate. #321 sets up
   the volume and the variable, and checks the instance count, the volume and the runtime on
   staging.
3. **Nothing usable at rest.** A session's identifier is 32 random bytes (base64url), held only in
   the browser's cookie. A row is keyed by the identifier's SHA-256. Its data (the access token for
   each audience and the refresh token) is encrypted with AES-256-GCM, under a key derived from the
   identifier by HKDF-SHA256, with the row's key as additional data. The file alone, its copies and
   backups included, yields neither a cookie nor a token, and no key has to be kept as a secret.
4. **Lifetime.** A session ends 30 days after its creation (ADR-ARCH-044). An ended session is never
   read and is deleted when it is read. Ended rows are swept when a session is created.
5. **The cookie.** `__Host-Http-session`: `Secure`, `HttpOnly`, `SameSite=Strict`, `Path=/`, no
   `Domain`, a `Max-Age` equal to the session's remaining lifetime, and the identifier as its only
   value.
6. **CSRF.** Every request whose method is not GET, HEAD or OPTIONS must carry `X-CSRF: 1`, or it is
   refused 403. The Next.js proxy enforces this on every route (`src/proxy.ts`, no matcher), and each
   state-changing Route Handler enforces it again. Server Functions and form actions send no such
   header, so they are refused by design: a state change goes through the BFF's Route Handlers with
   the header.
7. **Forwarding.** `/bff/api/<path>` goes to the API's `/api/v1/<path>`, and `/bff/identity/<path>`
   to the identity host's `/api/v1/<path>`, through the generated clients' base URLs and `fetch`.
   - A base URL is the host's origin alone.
   - A segment that is empty, `.` or `..`, or holds `/` or `\`, is refused. So is a destination
     whose parsed origin or path leaves the target's `/api/v1/`.
   - The forward follows no redirect, and sends only `Content-Type`, `Accept` and the session's
     access token for that target. The browser's cookies are never forwarded.
   - Without a session, or without an unexpired token for that target, the answer is 401 and
     nothing is forwarded. A store that cannot be read is answered 503, and nothing is forwarded.
   - A request body that reaches 10 MiB, the size up to which Next.js buffers it for the proxy before
     passing a truncated body on without an error, or that does not match its `Content-Length`, is
     refused 413.
   - Until the ADR of ADR-ARCH-059 decision 8 (issue 321), the identity host's `me/codes` subtree is
     refused, and so is its `sign-in` subtree, the sign-in pages' own. Both are compared without
     regard to letter case, as ASP.NET Core routes them.
8. **The answer fails closed.** The browser receives the upstream's status, and a body only as JSON
   (`application/json`, `application/problem+json`).
   - The JSON's text, and every string literal in it, key or value, once its escapes are decoded, is
     checked for each token of the session. The literals are read from the text, so a member a
     later duplicate hides from JSON.parse is checked too. The checked bytes are sent unchanged, so
     no number loses its precision.
   - Any other non-empty body, unparseable JSON, or a match is answered 502.
   - The content type is the BFF's own. `Retry-After` is copied only as digits holding no token, and
     no other upstream header is copied.

   The upstreams' `/api/v1` issues no token, since the token endpoint is outside the allowlist, so
   this check is a defence in depth: it covers what JSON can encode.

## Consequences
- #321 deploys the web application with a Volume Mount holding `SESSION_DATABASE_PATH`, on one
  server, with rolling updates (no published host port, no custom container name). It checks this
  assumption on staging. Making the web application multi-server, or moving it to Swarm, reopens
  this decision: Coolify refuses persistent storage there, and the sessions would not be shared.
- A change to the `sessions` table stays readable and writable by the previous release, since both
  run during a rolling update: additive columns with defaults, never a rename or a drop, as
  ADR-ARCH-024's expand/contract does for the database.
- `DatabaseSync` is synchronous. A statement that waits for the other container's lock blocks the
  process's event loop for at most the busy timeout, so every statement is a short one of its own
  and the timeout is 2 seconds rather than a longer one: a request slowed for 2 seconds during a
  rolling update is preferred to a process stalled longer.
- One refresh at a time per session (ADR-ARCH-059 decision 6) is the web sign-in sub-issue's. With
  two containers during a rolling update, a lock in memory does not serialize them. This store is
  where a per-session lease can be held.
- No backup: losing the volume signs everyone out, and nothing else is lost.
- `contract.md` §10 still lists "where the BFF keeps its sessions (decision 6)" as open. A change to
  the contract outside #315, a protected path it does not open, makes it cite this ADR.
- No Doppler secret is added (ADR-ARCH-025): the store needs no key of its own.

## Alternatives considered
- **In memory, in the server process.** Rejected: every deployment, which on staging is every push
  to `main`, would sign everyone out, and during a rolling update the two containers would each hold
  half the sessions. Coolify's own guidance is that sessions "should not exist only in one
  container".
- **PostgreSQL, on the product's database.** Rejected for now: it needs a database role, migrations
  in the runner, and a connection secret in `saas-btp-web`, to serve one host that needs nothing
  beyond one server. It is the path when the web application runs on several servers.
- **Redis or Valkey.** Rejected: a new service to deploy, secure, persist and back up, for the same
  single-server need.
- **The tokens in an encrypted cookie.** Rejected by ADR-ARCH-059 decision 6 and RFC 10017 §6.1.2.3:
  the browser holds only the session's identifier.
- **A SQLite package (`better-sqlite3`).** Rejected: `node:sqlite` is built in, is a release
  candidate on the runtime the application uses, and adds no native dependency to the image.

## References
- Coolify, "Rolling Updates" (https://coolify.io/docs/knowledge-base/rolling-updates) and "Persistent
  Storage" (https://coolify.io/docs/knowledge-base/persistent-storage), read 2026-12-07.
- Node.js v24, "SQLite" (https://nodejs.org/docs/latest-v24.x/api/sqlite.html), read 2026-12-07.
- Next.js 16.5.0's bundled guides (`node_modules/next/dist/docs/`): Route Handlers, Proxy, the
  backend-for-frontend guide, `cookies`, `proxyClientMaxBodySize`.
- RFC 10017 §6.1 (the BFF), as ADR-ARCH-059 cites it.
