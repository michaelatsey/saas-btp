# ADR-ARCH-083 — What a field device receives and when it stops: one access rule for every synchronized query, a 9-minute sync token, synchronization that stops when replication stalls

Status: accepted
Date: 2026-12-22
Refs: issue #519, parent #364; its design record (ADR-ORG-017):
https://github.com/michaelatsey/saas-btp/issues/519#issuecomment-7960311785 (choices D1 to D3, checks V1
to V8) and https://github.com/michaelatsey/saas-btp/issues/519#issuecomment-7960312391 (rejected options,
evidence, assumptions); the maintainer's answers, with checks V9 and V10:
https://github.com/michaelatsey/saas-btp/issues/519#issuecomment-7960545568; #516; ADR-ARCH-025;
ADR-ARCH-027; ADR-ARCH-028; ADR-ARCH-032; ADR-ARCH-044; ADR-ARCH-053; ADR-ARCH-057; ADR-ARCH-059;
ADR-ARCH-062; ADR-ARCH-082.
Amends, for the sync audience only: ADR-ARCH-044 decision 1 and ADR-ARCH-057 decision 2 (the lifetime of
an access token) and ADR-ARCH-059 decision 9 (its 10-minute token, and its bound).

## Context
PowerSync sends rows to the devices from its own copy of the database, fed by replication. It evaluates
neither row level security nor `access.may_act_in`, and it does not check the session (ADR-ARCH-059
decision 9). So the right to act is written a second time, in its configuration, and a withdrawal takes
effect only once it has replicated.

A local test on the service's image, version 1.31.1, showed that:
- one shared relation gives the rows `access.may_act_in` admits, in the five cases of #519;
- a role with the `replication` attribute reads the changes of tables on which it has no grant;
- an open HTTP stream closes when its token expires, which the service judges on its own clock;
- with replication cut, the service reports a delay of 0 and answers its probes, and a new connection
  still receives the rows of a workspace whose access has ended.

Claude and Codex signed the third choice of the record (section 5). The first (sections 1 to 3) had
Codex's agreement with checks and waited for the maintainer. On the second (section 4) they disagreed, and
the maintainer decided. Section 6 was added by the maintainer after the record: the two designers did not
examine it together. Nothing was run on a phone, on hosted Supabase, on PowerSync's cloud or over
WebSocket: the checks do it.

## Decision

### 1. One access rule filters every synchronized query
- One Sync Streams file, in the repository under `infra/`, the same in every environment.
- One shared relation: `access.workspace_accesses` not ended, joined to `access.workspaces` on workspace
  and organization, and to `access.profiles` on the token's account (`auth.user_id()`).
- Every query filters on it, lists its columns, leaves out rows marked deleted, and uses no parameter
  chosen by the client. CI refuses any other form.
- Devices receive the identifier and name of their workspaces, then only the tables and columns that a
  process's `contract.md` names. Nothing of `identity`.
- A CI suite runs the committed file on the real service image, pinned by digest, and compares what is
  received with `access.may_act_in`.

### 2. The replication role
- `saasbtp_sync`, in `infra/supabase/roles.sql`: `login`, `replication`, no `bypassrls`, it owns nothing.
  The maintainer creates it, one per environment.
- DbUp scripts add a table to the publication `powersync` one at a time, with a `select` grant and a
  policy for that role alone. A test requires publication, grants, policies and file to match.
- Its credential is treated as able to read the whole database: PostgreSQL's `replication` attribute
  covers physical as well as logical replication. The maintainer accepts it for the service on our own
  server; giving it to a provider's cloud is a new question.
- It has a Doppler project of its own, `saas-btp-sync`, read by the service alone: not by the API, the
  identity host, the agents or GitHub Actions. Its rotation is written down and tried before real data.
- ADR-ARCH-053 stands: identity stays in the shared database.

### 3. An access that ends
- The rows of the workspace leave the device at its next synchronization once the withdrawal has
  replicated. The application then deletes that workspace's applied operations, except one with a photo
  not yet received.
- Waiting and refused operations stay (ADR-ARCH-082 section 1).
- The ordinary delay of replication, usually seconds to minutes, is accepted without a guaranteed
  maximum. A failure that lasts is section 6.

### 4. A session that ends
- A refresh with `scope=sync` gives a token of 9 minutes. The other access tokens stay at 10.
- The device then receives nothing later than 10 minutes after its session's end: 9 minutes, at most 20
  seconds of late clock, at most 40 to close the stream.
- Every minute the identity host compares the service's HTTP `Date` header with its own clock. More than
  20 seconds behind, or no good measure for 3 minutes: it refuses `scope=sync` as when no sync audience is
  set (`invalid_scope`, the refresh token not redeemed, the session untouched), and alerts the operator as
  in section 5.
- **Accepted by the maintainer:** a service clock that jumps back after a token is issued extends that
  token by up to the size of the jump, which nothing bounds in advance. The 10 minutes hold while that
  clock is right.
- Devices reach the service directly over TLS, on its own hostname. It trusts the identity host's keys
  only, with no shared secret and no development token. Its metrics, administration and storage have no
  public route.

### 5. A delay that lasts is noticed
- A job of the identity host reads PostgreSQL's replication slots every minute, and the service's own
  delay figure. The condition is: for 10 minutes, a change not confirmed, no active slot, a figure above 10
  minutes or unreadable, or the database unreadable; or, at once, a slot lost or missing on two runs.
- The operator receives an e-mail at `Messages__OperatorEmail` when the condition starts, every 4 hours
  while it lasts, and when it ends, sent as ADR-ARCH-062 sends its alerts. It points to a short procedure.
- An incident survives a restart of the host (V6).

### 6. While that condition holds, synchronization stops by itself
- The identity host also refuses `scope=sync`, with the refusal of section 4, and issues again without
  intervention once the condition clears. Streams already open end with their token.
- A withdrawal that has not replicated is then exposed for about 22 minutes at most: 12 to detect the
  condition, 9 for the last token, less than 1 to close.
- Meanwhile nobody receives anything new, those whose access is intact included. The maintainer prefers
  this to data reaching a person whose access has ended.
- People keep working: the local database stays usable, and captures leave through the API, whose tokens
  are not concerned (ADR-ARCH-082 section 2).

### 7. Verification
The criteria of V1 to V8 are in the design record, those of V9 and V10 in the maintainer's answers. An issue
that builds a part names those it covers on a line `Implements design: ...` (ADR-ORG-017); for V9 and V10 it
copies the criterion into its body, since the record does not hold them.

| Expected result (#519) | Reached by | Verified by |
|---|---|---|
| 1. Only the person's workspaces, only what is published | Sections 1 and 2 | V1, V2 |
| 2. A withdrawal removes the rows and keeps unsent captures | Section 3 | V2, V3, V4 |
| 3. A delay that lasts is noticed | Sections 5 and 6 | V5 to V10 |
| 4. A session that ends stops within a bound | Section 4 | The gate below |
| 5. A modified client obtains nothing more | Sections 1 and 4 | V2, the gate |
| 6. The same answer as `access.may_act_in` | Section 1 | The CI suite, V2 |
| 7. Shown with synthetic data first | The gate | All |

**The gate, before any real data,** on the deployed service, over HTTP and WebSocket, with a raw client that
ignores expiry and with slow readers: end a session just after its token is issued, and let one expire.
Nothing reaches the client later than 10 minutes after the end, a reconnection gives nothing, and another
session continues. The `Date` header agrees with the clock that judges expiry. A transport that fails is
closed. If none passes, synchronization stays closed and a new decision starts from an ingress that cuts
the streams, Codex's proposal. CI repeats the gate with short tokens at each upgrade of the image.

## Consequences
- `Identity__SyncAudience` stays unset until sections 1 to 6 are built, so no device synchronizes before
  then. The gate then runs with synthetic data only.
- Nothing ends an access today: no process and no screen does. Real data waits for BP-005 or a written
  procedure (V4).
- The issue that builds section 4 changes BP-002's `contract.md` where it describes the sync token, and the
  test that expects 600 seconds for every audience.
- A long first copy, or a new version of the file, can raise the delay: only the slots that serve devices
  count (V7), or an upgrade would stop synchronization.
- To establish first: hosted Supabase lets the maintainer create a role with `replication` and connect as it
  directly; OpenIddict gives one access token its own lifetime without passing it to the next refresh; the
  provider exposes the delay figure, or its alerts replace it (V8).
- Not decided: where PowerSync runs in production (#516, D5), and what becomes of the data on a phone that
  never reconnects, a rule for `process.md` (#364). Restricting the database to known addresses is weighed
  with production: on Supabase it applies to every connection, the deployment's from GitHub Actions
  included.

## Alternatives considered
- **An ingress of ours that cuts streams 60 seconds before a 10-minute token expires** (Codex). It holds
  against a clock that jumps back, but is one more component on the path of every stream, written and
  operated by one person. Kept as the first proposal if the gate fails.
- **A much shorter token.** More refreshes on the session's single chain, and an unknown clock would still
  leave no guarantee.
- **Alert the operator without stopping synchronization.** The exposure would last until someone reads the
  e-mail.
- **Trust the service's delay figure and probes.** They showed nothing during a complete stall.
- **A role with `bypassrls`,** as the service's documentation advises. Excluded by ADR-ARCH-032 decision 4,
  and not needed.
- **Separate databases for identity and synchronized data.** Two databases of one server would not stop
  physical replication, and two servers would cost transactions, migrations and backups in double.
- **An endpoint of ours that returns what changed.** No second rule and no replication credential, but we
  would write the download protocol, deletions and local consistency (ADR-ARCH-059 decision 2).

## References
Read on 2026-12-22:
- PostgreSQL, CREATE ROLE: https://www.postgresql.org/docs/current/sql-createrole.html
- PowerSync, source database setup: https://docs.powersync.com/configuration/source-db/setup
- Supabase, network restrictions: https://supabase.com/docs/guides/platform/network-restrictions;
  https://supabase.com/kb/troubleshooting/database-connection-timeouts-or-refused-connections-when-network-restrictions-are-enabled-223da1
