# ADR-ARCH-087 — The web application on staging: its own workflow, a rolling update on one session volume, after the API and the identity host, never an image older than this decision

Status: accepted
Date: 2026-12-24
Refs: issue #321, parent #255; #315 (the session store); #316 (the image); #320 (the web client); #323 and #326
(signing in and out); #524 (Coolify behind Cloudflare Access); #529 (the browser's address); BP-002 contract.md
sections 6, 8 and 10.
Extends: ADR-ARCH-024, ADR-ARCH-025, ADR-ARCH-030 and ADR-ARCH-039 to the web application's deployment to
staging. Settles what ADR-ARCH-064 decision 2 and ADR-ARCH-068 decisions 1 and 3 leave to #321.
Amends: ADR-ARCH-068 decision 3, its last point, for the automatic delivery only (decision 3 below), and
decision 7, its last sentence (the web image is deployed nowhere). The rest of both stands.
Supersedes: none.

## Context
The web application's image is built, attested and published with every commit of `main` (ADR-ARCH-068) and was
never deployed. Its server keeps the sessions in one SQLite file, which the two containers of a rolling update
share (ADR-ARCH-064). It has no access to the database.

What Coolify does, read on 2026-12-24 in its documentation and in its source at v4.7.13. The version installed is
not recorded here:
- In a rolling update, the new container starts beside the old one, which is stopped once the new one's health
  check passes. An unhealthy new container is removed, the old one kept, and the deployment ends as `failed`.
- With the dashboard's health check off, a Docker Image application's new container counts as ready once started.
- A published host port, a consistent or custom container name, or a custom IP turns the rolling update off: the old
  container is then stopped first.
- A new volume is named `<resource UUID>-<name>`, kept across deployments, and local to its server.
- The server's disk usage alert measures the file system of `/`.
- The automated Docker cleanup keeps unused volumes unless told to delete them.

## Decision
1. **An application and a workflow of its own.** The web application is a third Coolify Docker Image application,
   deployed by digest by `.github/workflows/deploy-web-staging.yml`: called by `deliver-api-staging.yml`, and
   dispatched by hand from `main` with a full SHA. The workflow resolves the digest of the commit's image, checks its
   revision label, verifies its attestation with ADR-ARCH-030 point 6's policy, applies point 15's ordering rule,
   read from this application, then changes the digest and follows the deployment to its end. It runs no migration
   and receives no Doppler token. It is in the one concurrency group of staging (`deploy-api-staging`).
2. **A rolling update**, as the API's and unlike the identity host's: the state is on the volume, not in memory.
   Every automatic run deploys, whether or not the image changed. The workflow refuses an application whose health
   check is off in Coolify, before it changes anything: a broken image would replace the one that serves.
3. **After the API and the identity host, in the automatic delivery.** The job needs both deployments to have
   succeeded: a release of the web application may call what its own commit adds to them, while the servers keep
   supporting the release before. When one of them fails, the web application stays at its release.
   - ADR-ARCH-068 decision 3 says that a failure of the API or of the identity host must not refuse the web
     application's deployment. That no longer holds for the automatic delivery.
   - It still holds for the health check, which calls neither, and for a run by hand, which is the way out: it
     depends on neither. The next push whose three deployments succeed is the other.
4. **Never an image older than this decision.** A commit that does not hold `deploy-web-staging.yml` is refused, by
   hand too. Three things set that limit: the first published image's generated values count as disclosed
   (ADR-ARCH-068 decision 2), an image before #533 does not limit the sign-ins (ADR-ARCH-086 decision 2), and one
   before this decision does not send decision 6's header.
5. **The application in Coolify.** One application on one server, neither Swarm nor multi-server.
   - A Volume Mount at `/var/lib/saas-btp-web`, the empty directory the image creates for its user, with
     `SESSION_DATABASE_PATH` at `/var/lib/saas-btp-web/sessions.db`.
   - Port 3000. No host port, consistent or custom container name, or custom IP.
   - The health check on, type CMD, `node /app/apps/web/healthcheck.mjs`, with the Dockerfile's timings (interval
     5 s, timeout 5 s, 10 retries, start period 5 s).
   - Its settings from the Doppler config `saas-btp-web` / `stg`, each referred to by a variable of the application.
     `IDENTITY_CLIENT_PRIVATE_KEY` is the only secret among them.
   - Its hostname behind the ingress of ADR-ARCH-084, whose decision 5 holds for it too: `WEB_KNOWN_PROXY` is the
     reverse proxy's fixed address, as the web container sees it.
6. **No search engine indexes it.** Every answer carries `X-Robots-Tag: noindex`, set in `apps/web/next.config.ts`, in
   every environment: the public site is another application (ADR-ARCH-059). No `robots.txt` forbids crawling, since
   a crawler that may not read a page does not see its header.
7. **How the session volume is watched.** It has no size of its own: it is full when the server's disk is. Coolify's
   disk usage alert of that server therefore watches it, on two conditions checked when the application is
   created: Docker keeps its volumes on the file system of `/`, and a notification channel receives the alert. If
   the volumes are on another file system, that one needs an alert of its own before the application is exposed.
   The automated Docker cleanup must keep unused volumes: this one is unused whenever the application is stopped.
   - With the disk full, the container stays healthy (ADR-ARCH-068 decision 3): the sessions are read, but no one can
     sign in, and a refreshed token cannot be kept.
8. **What staging accepts.** Production decides its own.
   - The way back is a run by hand of an earlier commit that decision 4 allows. It lasts until the next automatic
     delivery.
   - A failed identity host deployment holds the web application's back.
   - Sign-ins may be evicted by a client that rotates its IPv6 address (ADR-ARCH-086): settled before the pilot.
   - Losing the volume signs everyone out (ADR-ARCH-064).

## Consequences
- The web client's settings of the identity host (`Identity__WebClient__RedirectUri`, `Identity__WebClient__PublicKey`)
  must be there before the web application is used. The identity host reads them at its start, and an automatic run
  may leave it as it is (ADR-ARCH-085 decision 5): after setting them, deploy it by hand.
- An automatic deployment needs an application that already points at a digest of `main` (ADR-ARCH-030 point 15). One
  created in Coolify from a digest has `@sha256` at the end of its image name, which the rule refuses: it is
  removed by hand.
- The steps shared with `deploy-api-staging.yml` are kept the same by a test. A change of the verification policy is
  made in every workflow that holds it.
- Renaming or moving `deploy-web-staging.yml` changes which commits may be deployed (decision 4).
- The settings of decisions 5 and 7 are in Coolify's dashboard. The workflow checks the health check only; the rest
  is checked by the maintainer.

## Alternatives considered
- **Beside the two other deployments, as the identity host's is beside the API's.** Rejected: the group's queue is not
  ordered, so a web release could serve before the server it calls.
- **A job in `deploy-api-staging.yml`.** Rejected: a rollback of one would move the other.
- **Skipping a run that changes nothing of the image.** Not retained: a rolling update ends no session.
- **A minimum commit written as a SHA.** Rejected: this decision's own commit is not known before it is merged.
- **A `robots.txt` that forbids everything, or a header added by the ingress.** Rejected: the first hides the header
  and does not prevent indexing by itself; the second is outside this repository, where no test holds it.
- **A probe that writes to the volume.** Rejected by ADR-ARCH-068 decision 3.

## References
Read on 2026-12-24:
- Coolify's documentation: https://coolify.io/docs/applications/deployments/rolling-updates,
  https://coolify.io/docs/core/persistent-storage/storage-mounts/overview,
  https://coolify.io/docs/applications/configuration/health-checks,
  https://coolify.io/docs/core/infrastructure/servers/automated-docker-cleanup,
  https://coolify.io/docs/core/notifications/events,
  https://coolify.io/docs/integrations/security/using-secret-managers.
- Coolify's source, https://github.com/coollabsio/coolify, v4.7.13: `ApplicationDeploymentJob` (`rolling_update`,
  `health_check`, `stop_running_container`), `Server::storageCheck`, `ServerStorageCheckJob`.
- Next.js 16.5.0's bundled guide, `headers` in `next.config.js`.
