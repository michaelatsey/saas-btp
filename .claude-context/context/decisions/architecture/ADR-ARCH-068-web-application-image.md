# ADR-ARCH-068 — The web application image: `next start` on the lockfile's production install, a Node.js health probe of its own, published as a fourth entry of the API images' workflow

Status: accepted
Date: 2026-12-12
Refs: issue #316; #321; ADR-ARCH-022; ADR-ARCH-025; ADR-ARCH-030; ADR-ARCH-036; ADR-ARCH-039;
ADR-ARCH-059; ADR-ARCH-064; ADR-ARCH-065.

## Context
ADR-ARCH-059 decision 3 runs the web application (`apps/web`) with `next start` in a container,
self-hosted. ADR-ARCH-022, ADR-ARCH-030 and ADR-ARCH-039 decide the build, the publication and the
health check of the API's images, and ADR-ARCH-065 extends them to the identity host. This ADR
extends them to the web application. Its deployment is #321.

Facts the decision rests on, read or observed on 2026-12-12:
- [DOC] Next.js 16.5.0, `output`: a `standalone` build starts its own `server.js` "instead of
  `next start`", and [CODE] `next start` warns that it does not work with that output.
- [CODE] `.github/workflows/ci-api.yml` runs on every push to `main`, with no paths filter, and
  `deliver-api-staging.yml` calls `publish-api-images.yml` after it: an entry of that workflow is
  published for every push, one that changes the web application only included.
- [CODE] The BFF opens its session store at its first use, not at start (ADR-ARCH-064), so a server
  whose volume is unusable starts and serves its first page.
- [DOC] Next.js 16.5.0, `connection`: a query of a synchronous database driver completes during
  prerendering unless `connection()` is awaited before it.
- [CODE] pnpm 11.9.0's `deploy --legacy` resolves versions again; `install --prod
  --frozen-lockfile` installs the lockfile's.
- [CODE] `next build` generates keys and writes them in `.next` (decision 2).

## Decision
1. **The image.** `ghcr.io/michaelatsey/saas-btp-web`, a private GHCR package as ADR-ARCH-030 §1
   sets it, built from `apps/web/Dockerfile` for `linux/amd64`, with the repository root as context
   filtered by the root `.dockerignore` (ADR-ARCH-022 §1, §2).
   - One base image, the official `node:24-trixie-slim`, by digest (ADR-ARCH-022 §6), written once:
     every stage starts from it. The build fails when its Node.js is older than 24.15, which the
     session store needs (ADR-ARCH-064 decision 1).
   - It runs `next start` on the production dependencies the lockfile pins, installed by the pnpm
     of the root `package.json`, with the built `.next`. Nothing is installed in the final stage.
   - It runs as the base image's non-root user `node`. Only the two directories Next.js writes to at
     run time, `.next/cache` and `.next/server/route-cache`, and the empty
     `/var/lib/saas-btp-web`, belong to that user. The last is where a deployment can mount the
     session file's volume: a new Docker volume takes its owner. #321 decides the mount and
     `SESSION_DATABASE_PATH`.
   - It listens on all interfaces, at the port `PORT` sets, 3000 in the image. `PORT` is the only
     setting of the port: `--port` is never added to its command, since the probe cannot see it.
2. **No secret, certificate or Doppler CLI in the image: ADR-ARCH-065 decision 2 holds, with one
   precision.** No `ARG`, `ENV` or secret mount carries one, and the three settings of the server
   have no default in the image. The allow-list lets in only the files the Dockerfile copies, and
   keeps certificate and key files of `apps/web` and of the two client packages out, as it does the
   identity host's. It is shared by every image (ADR-ARCH-022 §2), so these files now enter the
   other images' build contexts, and theirs this one's; each Dockerfile copies only its own.
   The precision: the only key material in the image is what `next build` generates, new at each
   build, and writes in `.next`, where the server reads it. It is kept as generated: it is no
   credential of the platform or of a person, the server does not serve these files, and removing it
   would alter the build's output.

   | Field | Files, under `.next` | What a holder of the image can do with it against a server running that image |
   |---|---|---|
   | `previewModeId` | `prerender-manifest.json`, `server/preview-props.json` | Next.js accepts it from any request, although the application never calls `draftMode()`. As the `__prerender_bypass` cookie, it renders a page in draft mode, past the prerendered copy. As the `x-prerender-revalidate` header, it renders a prerendered page again and replaces the copy, and it makes the request skip `src/proxy.ts`. As the `x-next-revalidate-tag-token` header, it lets the request name cache tags whose entries are rendered again |
   | `previewModeSigningKey`, `previewModeEncryptionKey` | the same two | Forge the signed and encrypted data of preview mode, which only the Pages Router reads; the application has none |
   | `encryptionKey` | `server/server-reference-manifest.json`, `server/server-reference-manifest.js` | Read and forge the encrypted arguments bound to a Server Function; the application has none |

   None of it opens a session or gives a person's or a client company's data. A page rendered again or
   in draft mode holds what the plain request gets, and costs the server a rendering. A request that
   skips the proxy skips its CSRF check and its 403 for Server Functions: each Route Handler that
   changes state checks the header again (ADR-ARCH-064 decision 6) and reads the session itself, and
   there is no Server Function to reach. A foreign site cannot make a browser send that header
   without the server's consent (CORS), which it never gives. That is why these values are accepted.
   The point is reopened by using Draft Mode, preview data, the Pages Router or Server Functions, and
   by any check made in `src/proxy.ts` that the route does not make again.
   The package is private, but GitHub may create it public (ADR-ARCH-030, Context): the values of the
   first image published count as disclosed, so #321 deploys a later one.
3. **The health check.** `GET /health/ready` of the web application answers 200 when its session
   store opens, can be read and is not read-only, and 503 when not, with an empty body and the cause
   in the server's log. A server started with a setting missing or invalid answers 500 to every
   request, this one included, before any route runs: the start-up check that does so
   (`src/instrumentation.ts`) is unchanged. The probe below counts a 500 as it counts a 503, so a
   healthy container has a valid configuration. The route is evaluated on every request.
   - It reads the sessions' table, since opening the file reads its schema only, then runs a write
     that changes nothing, since SQLite opens a file it may not write to as read-only without an
     error. A lock another container holds counts as a usable store and is not waited for, since the
     server is one thread.
   - It writes nothing, so it does not see a volume that fills up, or becomes read-only, once the
     file is open. The sessions are still read then and only writes fail: taking the container out of
     service would sign everyone out of a server that still serves them. #321 decides how the volume
     is watched.
   - It calls neither the API nor the identity host: their failure must not take the web application
     out of service nor refuse its deployment.

   The image has no .NET runtime, so ADR-ARCH-039 §2's probe cannot run in it, nor `curl` or `wget`.
   Its probe is `apps/web/healthcheck.mjs`, on Node.js built-ins only: one `GET` of that path on
   127.0.0.1 at `PORT`, with no proxy and no redirect followed, 4 seconds at most for the whole
   exchange, exit 0 on a 2xx and 1 otherwise with the cause on one line of standard error. The
   Dockerfile declares, with the options of ADR-ARCH-039 §4:
   `HEALTHCHECK --interval=5s --timeout=5s --start-period=5s --retries=10 CMD ["node", "/app/apps/web/healthcheck.mjs"]`.
   Coolify's check of the web application is #321's.
4. **The image checks: ADR-ARCH-065 decision 4 holds.** `ci-api-images.yml` builds the image on
   every pull request in its one `api-images` job, even when another image failed, and fails when it
   does not build, would run as root or declares no HEALTHCHECK. It also starts the container, with
   a volume for the session file and base URLs that answer nothing, and fails unless it becomes
   healthy and its user can write to the two directories Next.js writes to (decision 1): a package the
   server needs but that the production install leaves out builds, and fails only when the server
   starts. That check is made on pull requests only; the publication applies its own copies of the
   two others.
   `scripts/ci/identity-image-workflows.test.sh`, which checks how the workflows treat the identity
   host and web application images, runs in the same job.
5. **Publication: a fourth entry of `publish-api-images.yml`.** One `sha-<full SHA>` tag, created
   only on a digest attested by the run that pushed it, in ADR-ARCH-030 §4's order with the
   HEALTHCHECK check, and verified with its §6 policy.
6. **Commits before the image: ADR-ARCH-065 decision 6 holds**, for `apps/web/Dockerfile`: a commit
   whose full history never held it skips the entry with a notice; one that lost it fails.
7. **What a failed web entry does to the API's delivery: ADR-ARCH-065 decision 7 holds.** It fails
   the `publish` job of `deliver-api-staging.yml`, so the API's staging deployment (`deploy`,
   `needs: publish`) does not run for that commit. The remedy is the same: dispatch
   `publish-api-images.yml` again for the commit, then `deploy-api-staging.yml` by hand.
   `deploy-api-staging.yml` is unchanged and the web image is deployed nowhere.
8. **What this extends.** ADR-ARCH-022 §1, §2, §6 and §8; ADR-ARCH-030 §1 (the package list), §3
   (the workflow publishes four images) and §4; ADR-ARCH-039 §4's options and §6's check. They stay
   accepted and unedited. ADR-ARCH-022 §3, §4, §5 and §7, on the .NET images and SDK, do not apply.

## Consequences
- The API's delivery to staging now waits for the web image and depends on what its build depends
  on, the npm registry included, for every push to `main`.
- A new package: the maintainer checks its visibility, and sets it private, right after its first
  publication (ADR-ARCH-030 §1; decision 2).
- The image is about 720 MB, of which Next.js and its compiler are about 310 MB. `shadcn`, which
  only the build uses, is a production dependency today, so it is in the image with its own
  dependencies. `playwright-core` is in it too: `next` declares `@playwright/test` as an optional
  peer, which pnpm resolves from the workspace (`pnpm-lock.yaml`).
- The publication builds the image twice, to check it and to push it, and compares their digests
  (ADR-ARCH-030 §4). Since `next build` generates new values each time, two real builds would differ:
  the second must come from BuildKit's cache, as it does, or the entry fails before any tag.
- A file the server or its build newly needs at the root of `apps/web`, `public/` first, is added to
  the `.dockerignore` and to the Dockerfile, or the image lacks it.
- A base digest bump is made in one line, by hand, like the others (ADR-ARCH-022).
- Moving `apps/web/Dockerfile` changes which commits are skipped (ADR-ARCH-065, Consequences).

## Alternatives considered
- `output: "standalone"`: rejected; it replaces `next start`, which ADR-ARCH-059 decision 3 decides,
  by another server file. The smaller image it gives is a reason to reopen that decision, not to
  pass over it here.
- `pnpm deploy`: rejected; the form this workspace allows does not follow the lockfile.
- A distroless or Alpine base: rejected for now; the official Debian image runs the prebuilt glibc
  binaries CI tests with, and has a shell for diagnosis.
- `curl` in the image, or the .NET probe: rejected; a package to install, or a second runtime, for
  one request Node.js makes.
- Requesting `/` for the health check: rejected; the page is served while the session store cannot
  be opened.
- A health check that calls the API: rejected; decision 3.
- A workflow of the web image's own: rejected; ADR-ARCH-030 §6's policy names
  `publish-api-images.yml` as the signer, so it would need a second policy, and copies of every
  publication step. Decoupling the API's delivery from the web image is the reason to come back to
  it, if failures of the web entry prove frequent.

## References
- Next.js 16.5.0's bundled guides (`node_modules/next/dist/docs/`): `output`, `connection`,
  self-hosting ("Server Functions encryption key"); its code: `server/next.js`,
  `build/preview-key-utils.js`, `server/api-utils/index.js` (`checkIsOnDemandRevalidate`),
  `server/server-utils.js` (`getPreviouslyRevalidatedTags`), `server/next-server.js`
  (`runMiddleware`: "Middleware is skipped for on-demand revalidate requests"),
  `server/async-storage/draft-mode-provider.js`, `server/api-utils/node/try-get-preview-data.js`,
  `server/app-render/encryption-utils.js`.
