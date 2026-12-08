# ADR-ARCH-065 — The identity host image: built, checked, attested and published as the API image, with the API's probe; required from the commit that adds its Dockerfile

Status: accepted
Date: 2026-12-08
Refs: issue #291; #292; ADR-ARCH-022; ADR-ARCH-025; ADR-ARCH-030; ADR-ARCH-035; ADR-ARCH-036;
ADR-ARCH-039; ADR-ARCH-042; ADR-ARCH-044; ADR-ARCH-058.

## Context
ADR-ARCH-042 makes the identity host (`apps/api/src/hosts/SaasBtp.Identity`) a second runtime
image, and states in its Consequences that ADR-ARCH-022, ADR-ARCH-030 and ADR-ARCH-039 decide the
build, attestation, publication, deployment and health check of the API image and the runner only;
the delivery extends them to the identity host by new ADRs. This ADR extends the build, the image
checks, the attestation and the publication. The deployment, and the health check's behaviour
outside Development, are the identity host's deployment (#292).

The identity host maps `/health/live` and `/health/ready`. Readiness runs every check tagged
`ready`: the database check, given 3 seconds (`DatabaseHealthCheck.Timeout`); the field client,
the server keys and the delivery settings, which return at once without waiting on anything
(`Program.cs`, `DeliveryRegistration.cs`). The host sets no URL and listens on
`ASPNETCORE_HTTP_PORTS`, 8080 in the aspnet base image. Its project-reference closure is the
Identity module (Domain, Features, Adapters), `MicroKit.Domain`, `MicroKit.Result`, the copied
PostgreSQL provider with the libraries it references, and the persistence analyzer; it holds no
settings file and no certificate in the repository. Outside Development it reads its signing and
encryption certificates and its secrets from its environment (ADR-ARCH-044, ADR-ARCH-025).

`SaasBtp.Api.HealthProbe` (ADR-ARCH-039) takes no reference and names no host: one `GET` of
`/health/ready` on 127.0.0.1 at the first port of `ASPNETCORE_HTTP_PORTS`, 4 seconds at most.

`publish-api-images.yml` runs from `main` and checks out the commit it publishes, which may be
older than the workflow: a CI API run that ends after a later merge, a re-run, or a manual
publication. `deliver-api-staging.yml` deploys only once its `publish` job, the whole call of
`publish-api-images.yml`, has succeeded (`deploy`, `needs: publish`).

## Decision
1. **The image.** `ghcr.io/michaelatsey/saas-btp-identity`, a private GHCR package as ADR-ARCH-030
   §1 sets it, built from `apps/api/src/hosts/SaasBtp.Identity/Dockerfile`, next to the project,
   with the repository root as context filtered by the root `.dockerignore` (ADR-ARCH-022 §2). Its
   build stage runs on the same `sdk:10.0-noble` digest as the API's and the runner's, its final
   stage on the same `aspnet:10.0-noble` digest as the API's, for `linux/amd64`, as
   `USER $APP_UID`, nothing installed (ADR-ARCH-022 §1, §3, §4 as amended by ADR-ARCH-039 §1, §6,
   §7). It copies each project of the host's closure by its own folder, never a `tests/` folder
   (ADR-ARCH-035 §5), the Identity module and no Access project (ADR-ARCH-058), and publishes the
   host without generating its OpenAPI document. Its HTTP endpoint is set through
   `ASPNETCORE_HTTP_PORTS` only, as ADR-ARCH-039 §3 sets the API's.
2. **No secret, certificate or Doppler CLI in the image** (ADR-ARCH-022 §8, ADR-ARCH-025,
   ADR-ARCH-044). No `ARG`, `ENV` or secret mount carries one. The final stage copies only the
   host's publish output (`/app`) and the probe's (`/probe`). The root `.dockerignore` lets the
   identity host and the three Identity module projects back in; inside them it excludes, besides
   the files it already excludes everywhere (`.env*`, `appsettings.Development.json`,
   `http-client.env.json`), certificate and key files (`*.pfx`, `*.p12`, `*.pem`, `*.key`,
   `*.crt`, `*.cer`), so that a certificate kept beside the host for a local run never reaches
   the build context. The allow-list is shared by every image, as ADR-ARCH-022 §2 decides: the
   identity folders now enter the API's and the runner's build contexts, as the runner's project
   already enters the API's, and each Dockerfile copies only its own projects, so no identity file
   reaches the API or the runner image. The certificate and key exclusions name the identity
   host's folders only.
3. **The health check: the API's probe, unchanged.** The identity image publishes
   `SaasBtp.Api.HealthProbe` to `/probe` and declares the API image's HEALTHCHECK, in exec form:
   `HEALTHCHECK --interval=5s --timeout=5s --start-period=5s --retries=10 CMD ["dotnet", "/probe/SaasBtp.Api.HealthProbe.dll"]`.
   ADR-ARCH-039 §2, §3, §4, §6 and §8 apply to the identity image and its container as to the
   API's: the probe ships in it and runs in its container, and refuses any setting that would move
   the endpoint. The probe keeps its project, its name and its wording, which names the API.
   The probe's 4-second limit covers the whole readiness request, not only the 3-second database
   check: a failing readiness may end with the host's 503 or with the probe's own timeout, the
   database check not always ending on time (ADR-ARCH-039 §4's measure); both are unhealthy, and a
   run beyond 5 seconds is ended by Docker and counted as a failure all the same.
   The probe's behaviour outside Development (in Staging, with certificates, the known proxy and
   the delivery settings) and the Coolify check of the identity host's application are proven and
   decided by its deployment (#292), not here.
4. **The image checks.** `ci-api-images.yml` builds the identity image on every pull request, in
   its one `api-images` job, even when another image failed, and fails when it does not build,
   would run as root or declares no HEALTHCHECK. A project the host references that the Dockerfile
   or `.dockerignore` does not let in fails its restore or its build. `publish-api-images.yml`
   applies its HEALTHCHECK check to the API and the identity images, those its matrix marks
   `healthcheck: true`. ADR-ARCH-030 §4's order, as ADR-ARCH-039 §8 extends it, holds for the
   identity image: build, non-root check, HEALTHCHECK check, push by digest, attest, tag.
5. **Publication: a third entry of `publish-api-images.yml`.** The identity image is published by
   the same workflow as the API and the runner (ADR-ARCH-030 §3), as a third matrix entry: one
   `sha-<full SHA>` tag, created only on a digest attested by the run that pushed it (§2, §4), a
   published tag verified with ADR-ARCH-030 §6's policy, whose signer is that workflow, before it is
   reported (§5, §6). Its runs are in their own concurrency group per commit and image.
6. **Commits before the image.** The identity entry is required only for a commit whose history
   holds its Dockerfile. Right after checking that the commit is on `main`, it reads the commit's
   full history (`git log --full-history` on the Dockerfile's path, so that a merge that dropped the
   file is not mistaken for a commit that never had it):
   - the Dockerfile is in the commit: the entry goes on as any other;
   - it is not, and the history never held it: the commit predates the image; the entry ends
     successfully with a notice, publishing nothing, and the API and runner images of that commit
     are published and delivered as before;
   - it is not, and the history held it: the entry fails.
7. **What a failed identity entry does to the API's delivery.** A failed identity entry fails the
   `publish` job of `deliver-api-staging.yml`, so the API's staging deployment (`deploy`,
   `needs: publish`) does not run for that commit, as for a failed runner image today. A transient
   failure is completed by dispatching `publish-api-images.yml` again for the commit (an image
   already published from it is reported, not pushed), then `deploy-api-staging.yml` by hand.
   `deploy-api-staging.yml` is unchanged: it resolves, verifies and deploys the API and runner
   digests only (ADR-ARCH-030 §13).
8. **What this extends.** ADR-ARCH-022 §1 to §4, §6 and §8 to the identity image; its
   Consequences' digest rule now covers three Dockerfiles for the SDK digest and two for the
   aspnet digest, each moved in all of them at once. ADR-ARCH-030 §1 (the package list), §3 (the
   workflow publishes three images) and §4 (the order, for the identity image). ADR-ARCH-039 §2,
   §3, §4, §6 and §8, to the identity image and container. Nothing in them is superseded; they
   stay accepted and unedited.

## Consequences
- A new package: the maintainer checks its visibility, and sets it private, right after its first
  publication (ADR-ARCH-030 §1).
- The `api-images` job builds three images; it took about one minute for two (its last runs before
  this change), well inside its 20-minute timeout, which is unchanged.
- A bump of the SDK or aspnet digest touches the identity Dockerfile too; `ci-api-images.yml`
  builds it, so a bump that breaks it fails the pull request.
- The commit check follows the Dockerfile path the workflow on `main` names. A later move of the
  identity Dockerfile changes which commits are skipped: a commit that holds only the old path
  would be read as predating the image. Moving it revisits point 6.
- A commit whose identity entry fails is not deployed to staging automatically, even though its
  API and runner images may be published; point 7 gives the remedy.
- The probe's tests read both Dockerfiles' HEALTHCHECK, so a change to the probe's path or options
  that one Dockerfile does not follow fails the probe's tests on that pull request.
- Until #292, the identity image is published but deployed nowhere; nothing proves its probe
  healthy outside Development.

## Alternatives considered
- A probe of the identity host's own (`SaasBtp.Identity.HealthProbe`): rejected; it would copy a
  host-agnostic probe and its tests.
- A probe mode in the identity host: rejected for the reason ADR-ARCH-039 gives for the API.
- A publication workflow of the identity image's own: rejected; ADR-ARCH-030 §6's verification
  policy names `publish-api-images.yml` as the signer, so a second workflow would need a second
  policy, and a trigger of its own that the delivery would have to call.
- `continue-on-error` on the identity entry: rejected; a failed publication would pass unseen, and
  the identity image would not be required on any commit.
- Requiring the identity image for every commit: rejected; a commit made before this change, whose
  checkout has no identity Dockerfile, could then no longer be published nor delivered, a CI API
  run that ends after this merge included.
- Skipping the identity entry whenever its Dockerfile is absent at the commit: rejected; a commit
  that lost the Dockerfile would then pass for published.
- A per-Dockerfile ignore file (`<Dockerfile>.dockerignore`): rejected; it would replace
  ADR-ARCH-022 §2's single allow-list for every image, while each Dockerfile's COPY instructions
  already keep the other images' projects out.

## References
- Git documentation, `git log`, "History Simplification" (`--full-history`): the default mode
  follows a single TREESAME parent of a merge and drops the history of the others.
- GitHub Actions documentation, read 2026-12-08: "Expressions"
  (https://docs.github.com/en/actions/reference/workflows-and-actions/expressions: "A default
  status check of success() is applied unless you include one of these functions"; loose equality,
  strings compared without regard to case) and "Contexts"
  (https://docs.github.com/en/actions/reference/workflows-and-actions/contexts: "If you attempt to
  dereference a nonexistent property, it will evaluate to an empty string", so an output a skipped
  step never set compares equal to neither `'true'` nor `'false'`).
