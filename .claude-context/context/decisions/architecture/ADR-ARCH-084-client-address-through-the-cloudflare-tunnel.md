# ADR-ARCH-084 — The visitor's address through the Cloudflare Tunnel: the last `X-Forwarded-For` value, written by Cloudflare's edge, each hop trusting only the one before it

Status: accepted
Date: 2026-12-22
Refs: issue #457, parent #255; #292 (the identity host's deployment); #321 (the BFF); BP-002 contract.md
sections 6 and 10; ADR-ARCH-055 decisions 1, 4, 7 and 8; ADR-ARCH-059 decision 8; ADR-ARCH-076.
Supersedes: ADR-ARCH-055 decision 7. The rest of ADR-ARCH-055 stands.

## Context
The per-IP limits (ADR-ARCH-055 decision 4, ADR-ARCH-076) and Siteverify's `remoteip` need each visitor's own
address, and no client may choose it. ADR-ARCH-055 decision 7 assumed that Coolify's reverse proxy, Traefik,
was the first machine a visitor reached, and so the one that wrote the visitor's address.

That is no longer so. On 2026-12-15 the maintainer decided that the hosts are reached through ATSE & Co's
public ingress, built outside this repository:

    visitor -> Cloudflare -> tunnel -> cloudflared -> Traefik -> application

Cloudflare ends the visitor's TLS. The tunnel is encrypted. cloudflared speaks plain HTTP to Traefik on a
network reserved to the two, and Traefik speaks plain HTTP to the application. Two proxies now stand between
Cloudflare and the application, and neither sees the visitor's connection.

What the sources state, read on 2026-12-22:
- Cloudflare, "Cloudflare HTTP headers": with no `X-Forwarded-For` in the visitor's request, the header "has
  an identical value to the `CF-Connecting-IP` header"; with one, "Cloudflare will append the IP address of
  the HTTP proxy connecting to Cloudflare to the header". "An authenticated origin connection does not make
  client-supplied entries in `X-Forwarded-For` trustworthy." Pseudo IPv4, set to overwrite headers, replaces
  the value with a pseudo IPv4 address.
- Cloudflare, "Cloudflare Tunnel": the connection is "outbound-only, post-quantum encrypted".
- Traefik, "EntryPoints": `forwardedHeaders.trustedIPs` sets "the IPs or CIDR from where Traefik trusts the
  forwarded headers information". With `forwardedHeaders.notAppendXForwardedFor`, Traefik "will not append the
  client's `RemoteAddr` to the `X-Forwarded-For` header. The existing header is preserved as-is. If no
  `X-Forwarded-For` header exists, none will be added."
- Traefik's source (`forwarded_header.go`): the `X-Forwarded-*` headers of a peer that is not trusted are
  removed. The page above does not say so.
- Microsoft Learn: the Forwarded Headers Middleware "processes headers in reverse order from right to left";
  `ForwardLimit` is 1 by default; the peer "must match an entry in the KnownProxies or KnownNetworks lists
  before forwarded headers are processed".

## Decision
1. **The visitor's address is the last value of `X-Forwarded-For`, the one Cloudflare's edge writes.** The
   values before it come from the visitor and are never used.
2. **Each hop trusts only the hop before it.**
   - Traefik's entry point for the tunnel trusts cloudflared's address alone, and appends nothing.
   - The identity host trusts Traefik's address alone (`ClientAddress__KnownProxy`).
   - Both addresses are fixed.
   - Neither trusts a Docker gateway address: every process of the server that reaches a published port comes
     from it.
3. **The identity host's code is unchanged, and `ForwardLimit` 1 still holds.** The middleware stays first in
   the pipeline and reads `X-Forwarded-For` only. Traefik appends nothing, so the last value is the edge's
   although two proxies stand behind it, and one value is all the host needs. Two protections keep it from
   reading further left:
   - the known proxy: having taken the visitor's address, the middleware would go on only if that address were
     Traefik's;
   - the limit of 1, which stops it there whatever the known proxies are.

   One gap is known. ASP.NET Core reads the header's values as a list in which a double quote opens a quoted
   text. A visitor who sends a value with a quote that is never closed, such as `"6.6.6.6`, makes the edge's
   value part of that text: the host then reads no address and keeps Traefik's (run against the host's
   pipeline on 2026-12-22; whether Cloudflare and cloudflared pass such a value on was not observed). The
   visitor does not choose an address, but leaves their own limit for one that everyone who does the same
   shares, and Siteverify receives Traefik's address. ADR-ARCH-055's model did not have this gap, since Traefik
   removed what the visitor sent. Closing it needs a change of the host's code, in an issue of its own.

   `X-Forwarded-Proto` stays unread: the scheme belongs to the identity host's deployment (contract.md
   section 10, #292).
4. **The path that bypasses the tunnel is closed by the infrastructure.** If it opened again, Traefik would
   remove the header of a direct HTTP request, and the host would receive none. No visitor could choose an
   address, but every such request would count against Traefik's own.
5. **What must stay true at the ingress.** A change to one of these settings is made only with decision 7's
   staging checks run again.

   | Setting | If it is lost |
   |---|---|
   | Traefik appends nothing | The last value is cloudflared's address: all visitors share one limit |
   | Traefik trusts cloudflared | The header is removed: all visitors count against Traefik's address |
   | Traefik trusts nobody else, and its insecure mode is off | Whoever reaches Traefik from another trusted address chooses the address |
   | Cloudflare's Pseudo IPv4 does not overwrite headers | An IPv6 visitor is counted under a pseudo IPv4 address |
   | No Worker, transform rule or "Remove visitor IP headers" acts on `X-Forwarded-For` for these hostnames | The last value may no longer be the visitor's address |

6. **The web application's server stays open.** How the browser's address reaches the identity host on the
   requests the BFF forwards is ADR-ARCH-059 decision 8's open part. #321's ADR amends this decision, where
   ADR-ARCH-059 says ADR-ARCH-055 decision 7.
7. **Verification.** Observed by the maintainer on staging on 2026-12-22, over IPv4, on a temporary page that
   echoed the headers it received behind this ingress. VISITOR is the visitor's public address, compared with
   the one Cloudflare's own trace page gives.

   | Sent by the visitor | `X-Forwarded-For` received |
   |---|---|
   | Nothing | `VISITOR` |
   | `X-Forwarded-For: 6.6.6.6` | `6.6.6.6,VISITOR` |
   | Two headers, `6.6.6.6` and `7.7.7.7` | `6.6.6.6, 7.7.7.7,VISITOR` |
   | `X-Forwarded-For: 6.6.6.6`, directly to the server, without Cloudflare | The forged value does not arrive |

   The infrastructure work then reported the headers checked again over IPv6, and the direct access refused
   with 403.

   The host's side is held by `ClientAddressTests`: the last value taken from the forms above, a header from
   any other peer ignored, and one value read only; not decision 3's gap. The identity host itself was not behind this ingress when
   this was written: #292 deploys it, and checks there that a visitor is counted under their own address.

## Consequences
- Cloudflare reads in clear all the traffic of the hosts behind this ingress, codes and tokens included. Until
  now it saw only the browsers that solved a Turnstile challenge.
- When Cloudflare or the tunnel is down, these hosts are unreachable.
- cloudflared's and Traefik's addresses must stay fixed. If either changes, all visitors share one limit and
  can be refused together; and whatever takes the address left free is trusted in its place.
- This repository is public: the ingress's addresses, ports and versions are recorded with the ingress, never
  here.
- Local development is unchanged: with `ClientAddress__KnownProxy` unset, no forwarded header is read.

## Alternatives considered
- **Reading `CF-Connecting-IP`, which Cloudflare recommends.** Not retained: it needs a change of the host's
  code, and Traefik's source removes from an untrusted peer only the headers it manages, which this one is not.
  A request that bypassed Cloudflare could then choose its address.
- **`ForwardLimit` 2, for the two proxies.** Rejected: the header holds one value per appending hop, not per
  proxy, and only the edge's is wanted. With one known proxy it would change nothing; with a wider list it
  would remove a protection.
- **Trusting the Docker gateway's address.** Rejected in decision 2.
- **Cloudflare's proxy without a tunnel, with zone-level Authenticated Origin Pulls.** Not retained by the
  maintainer on 2026-12-15, in favour of the tunnel.

## References
Read on 2026-12-22:
- Cloudflare: https://developers.cloudflare.com/fundamentals/reference/http-headers/;
  https://developers.cloudflare.com/tunnel/;
  https://developers.cloudflare.com/rules/transform/managed-transforms/reference/.
- Traefik: https://doc.traefik.io/traefik/reference/install-configuration/entrypoints/;
  https://github.com/traefik/traefik/blob/master/pkg/middlewares/forwardedheaders/forwarded_header.go.
- Microsoft Learn, "Configure ASP.NET Core to work with proxy servers and load balancers":
  https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0.
