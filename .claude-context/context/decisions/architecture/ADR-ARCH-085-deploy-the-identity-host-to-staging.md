# ADR-ARCH-085 — The identity host on staging: its own workflow, one instance never two, the scheme read from the known proxy

Status: accepted
Date: 2026-12-23
Refs: issue #292, parent #255; #290 (its Coolify application and settings); #291 (its image); #457 (the ingress);
#526 (the observations left for later); ADR-ARCH-022 decision 6; ADR-ARCH-024; ADR-ARCH-025; ADR-ARCH-030;
ADR-ARCH-039; ADR-ARCH-041; ADR-ARCH-042 decision 7 and Consequences; ADR-ARCH-055 decision 4; ADR-ARCH-065;
ADR-ARCH-067; ADR-ARCH-074 decision 4; ADR-ARCH-084; BP-002 contract.md sections 6 and 10.
Extends: ADR-ARCH-024, ADR-ARCH-025, ADR-ARCH-030, ADR-ARCH-039 and ADR-ARCH-065 to the identity host's
deployment to staging.
Amends: ADR-ARCH-084 decision 3, its last paragraph (`X-Forwarded-Proto` stays unread); ADR-ARCH-041, the
daily schedule of the settings check. The rest of both stands.
Supersedes: none.

## Context
The identity host's image is built, attested and published with every commit of `main` (ADR-ARCH-065), and
its Coolify application exists on staging (#290), never deployed. ADR-ARCH-024 and ADR-ARCH-030 decide the
deployment of the API and of the runner only.

Three things set this host apart from the API:
- **It keeps state in memory**: the keys of the console's cookies (ADR-ARCH-074 decision 2), the key that binds
  the sign-in pages' steps, and the counts per client address (ADR-ARCH-055 decision 4). A restart ends the
  console's sessions and the sign-ins in progress. Two instances at once would refuse each other's steps and
  each count on its own.
- **It refuses plain HTTP.** Outside Development, OpenIddict answers 400 to a request that is not HTTPS. The
  proxy speaks HTTP to the host, and ADR-ARCH-084 left `X-Forwarded-Proto` unread: in Staging, discovery, the
  JWKS and `/connect/authorize` were all refused, the header included (run on 2026-12-23).
- **Its container is replaced by Coolify's rolling update**, which starts the new container before it stops
  the old one.

What Coolify does, read in its source at v4.4.6 and v4.7.13 and in its API's documentation. The version
installed is not recorded here:
- `POST /applications/{uuid}/stop` queues a job that removes the containers, then writes the status `exited`.
  Up to v4.5.0 a stop that failed was not reported, and `exited` was written all the same. From v4.5.1 it is an
  error, and the status stays as it was.
- `finished` is written once the new container is healthy. `failed` is written before the failed container is
  removed. `cancelled-by-user` is written as soon as the cancellation is asked, while the job may still be
  starting a container: "a deployment that already started to replace containers always finishes".
- A deployment job lasts 3600 s at most, longer than the GitHub job that asked for it.
- The application's status is refreshed every minute. While Coolify cannot reach a server, it writes all its
  applications `exited`, their containers still running.
- `container_present`, in the application's answer, is written `false` in two cases only: by a stop that
  removed the containers without an error, and by a refresh that listed the server's containers without this
  application's. Losing the server leaves it as it was. `server_status` says whether the server is reached.

## Decision
1. **An application and a workflow of its own.** The identity host is a second Coolify Docker Image
   application, deployed by digest by `.github/workflows/deploy-identity-staging.yml`: called by
   `deliver-api-staging.yml` in a job beside the API's, once every image of the commit is published, and
   dispatched by hand from `main` with a full SHA. It is not a job of `deploy-api-staging.yml`, because a change
   of the API must not restart this host. A failed deployment of the API does not hold it back.
2. **Verify, run the runner, then replace.** The workflow resolves the digests of the commit's runner and
   identity images, checks their revision label, and verifies both attestations with ADR-ARCH-030 point 6's
   policy before anything touches staging. It then runs that commit's runner by digest, with no argument, and
   replaces the application only on exit code 0. It runs the runner itself, although the API's deployment does
   too, so that the host always comes after the migrations of its commit; the runner skips the scripts already
   journaled.
3. **One concurrency group for staging**, the API deployment's (`deploy-api-staging`, `queue: max`, nothing
   cancelled): two runners never run at once.
4. **ADR-ARCH-030 point 15's ordering rule applies**, read from this application. A run by hand is not held to
   it.
5. **An automatic run that would change nothing stops before the runner.** All three must hold; any doubt
   deploys:
   - no commit after the one the application points at, up to the requested one, touched what makes the image:
     the paths its Dockerfile copies, the Dockerfile, `.dockerignore` and `publish-api-images.yml`;
   - the application is exactly `running:healthy`;
   - no deployment of it is under way (decision 6).

   Every commit is looked at, not the two ends compared. With A running, B changing the image and C reverting
   B, A and C compare equal: skipping C would let B, arriving later, pass the ordering rule and stay. A run by
   hand always deploys, since a changed setting needs a restart.
6. **"No deployment under way" is read, never assumed.** All pages of the application's deployments are read,
   until as many as the listing's count are held. Each must have ended: `finished`, `failed` or `skipped`,
   updated at least 5 minutes ago; `cancelled-by-user`, updated at least 60 minutes ago. Any other status counts
   as under way. The workflow waits 10 minutes at most, then fails. An answer it cannot read three times in a
   row fails too. It is read three times: before the skip and the runner, before the stop, and after the stop.
7. **One instance, never two** (ADR-ARCH-055 decision 4). `scripts/ci/coolify-single-instance.sh`:
   - refuses a Coolify older than v4.5.1, or whose version it cannot read, at every run and before the runner:
     only from that version does `exited` prove a stop;
   - stops the application, unless it already is. Stopped is `exited` or `exited:<health>`, nothing else, with
     `container_present` false and the server reached, read for 150 s on end, longer than two refreshes. The
     status alone proves nothing, as the server may be out of reach; an answer without those fields is no proof;
   - reads again that no deployment is under way and that the application is still stopped;
   - only then changes the digest, deploys, follows the deployment to `finished`, and waits for
     `running:healthy` with the digest it asked for.

   Each limit reached fails the run and changes nothing more. A deployment no longer followed is asked to be
   cancelled, as a best effort: the run fails all the same, and decision 6 protects the next one. The digest
   changes only while nothing runs, so `running:healthy` means that the configured digest is the running one.
8. **What staging accepts for it.** Production decides its own.
   - The host is down from the stop until the new container is healthy, and after a failed deployment until the
     next one. After a cancelled deployment, the next may be refused for up to an hour.
   - The way back is a run by hand of an earlier commit, but none older than the commit of this ADR: such an
     image reports itself healthy, on the loopback, and refuses every request behind the proxy.
   - The job may last 75 minutes, and an API deployment waiting in the group waits as long.
   - Two cases stay possible: a deployment started by hand in the dashboard between the last reading and the
     deploy request, which may run a second instance; and a stop still queued by a run that died or gave up,
     which may stop a later container.
9. **The scheme comes from the known proxy.** The Forwarded Headers Middleware also reads `X-Forwarded-Proto`,
   under ADR-ARCH-084's rules: from `ClientAddress__KnownProxy` only, one value, the last. OpenIddict's
   transport check stays on: a request without the header, with `http`, or from any other peer is refused. This
   amends ADR-ARCH-084 decision 3's last paragraph.
   - With an `X-Forwarded-For` the middleware cannot read (that decision's known gap, an unclosed quote), it
     stops before the scheme, so OpenIddict's endpoints refuse the request.
   - ADR-ARCH-074 decision 4 gives as its reason that the host does not process this header. The reason no
     longer holds; its rule does: the console's only accepted origin is `Messages__IdentityOrigin`'s, not the
     request's.
10. **The health check is unchanged.** The probe requests `/health/ready` on the loopback, which no transport
    check covers. Coolify's check of the application is the API's (ADR-ARCH-039).
11. **The database pool stays at 5 connections, with no `idle_in_transaction_session_timeout`.** A code request
    on the sign-in pages holds one connection while it takes a second, so five at once can wait on each other
    until Npgsql's timeout, and fail. Staging's users are testers: this is accepted there. Every call to an
    outside service is bounded, so no transaction stays idle without a limit. Production's values are decided
    with production.
12. **The reset and the settings check.** ADR-ARCH-042 has the environments reset at this deployment. On
    2026-12-23 every table of `access` and `identity`, and `auth.users`, `auth.identities` and `auth.sessions`,
    was empty on staging: there is nothing to delete. The daily check of the Supabase Auth settings stops with
    this deployment, as the issue asks; it can still be started by hand. Until the API's switch, a drift of
    those settings on staging is therefore seen only when someone runs it: accepted there, where only testers
    sign in.

## Consequences
- From this deployment until the API's switch, staging runs the identity host beside an API that still accepts
  Supabase Auth's tokens and refuses the identity service's. What ADR-ARCH-042 decision 7 and its Consequences,
  and with them ADR-ARCH-041 and ADR-ARCH-043, tie to "the deployment of the identity service" (the API's
  tokens, Supabase Auth's sign-ups and providers turned off) takes place on staging with that switch, in an
  issue of its own.
- The steps copied from `deploy-api-staging.yml` are kept the same by a test. A change of the verification
  policy is made in every workflow that holds it.
- An update of Coolify that changes the statuses or the shape of its answers makes the deployment fail, not
  proceed.
- A digest changed by hand in Coolify's dashboard is outside decision 5: the next automatic run may skip.

## Alternatives considered
- **A job in `deploy-api-staging.yml`**: rejected; every change of the API would restart the identity host, or
  that workflow would need two sets of conditions.
- **Coolify's rolling update**: rejected; two instances overlap at each deployment.
- **Coolify's consistent container name, which stops the old container first**: not retained as the guarantee;
  it is a dashboard setting this repository neither holds nor checks.
- **Comparing the images of the two ends**: rejected in decision 5.
- **Trusting the cancellation of a deployment**: rejected; Coolify's documentation says it may finish anyway.
- **Turning OpenIddict's transport check off**: rejected; the host would then answer plain HTTP from any peer.
- **HTTPS between the proxy and the host**: rejected; a certificate to hold and renew on a network of one
  server, for what the known proxy's header already states.

## References
Read on 2026-12-23:
- Coolify's source, https://github.com/coollabsio/coolify, v4.4.6 and v4.7.13 (`StopApplication`,
  `ApplicationDeploymentJob`, `Server::markResourcesAsExited`, the deployments' controller), and commit e49e540 (v4.5.1).
- Coolify's API: https://coolify.io/docs/api-reference/api/.
- Microsoft Learn, "Configure ASP.NET Core to work with proxy servers and load balancers":
  https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0.
- GitHub, "Control the concurrency of workflows and jobs":
  https://docs.github.com/en/actions/how-tos/write-workflows/choose-when-workflows-run/control-workflow-concurrency.
