# ADR-ARCH-086 — The browser's address through the BFF: a signed proof the identity host requires of every web session, the sign-ins one address may start, and the last `X-Forwarded-For` value read without its quotes

Status: accepted
Date: 2026-12-23
Refs: issue #529, parent #255; #321 (the web application's deployment, which sets the values and observes them on
staging); #522 (the two behaviours recorded in decision 4); BP-002 contract.md sections 3.2, 6, 8 and 10;
ADR-ARCH-055 decision 4; ADR-ARCH-059 decisions 6 and 8; ADR-ARCH-068 decision 2; ADR-ARCH-076.
The design, signed by its two authors, with its evidence and rejected options:
https://github.com/michaelatsey/saas-btp/issues/529#issuecomment-8003980808.
Settles: ADR-ARCH-059 decision 8.
Extends: ADR-ARCH-057 decision 4, for the sessions of `saasbtp-web`.
Amends: ADR-ARCH-084 decisions 3 and 6; ADR-ARCH-085 decision 9, its first bullet; ADR-ARCH-064 decisions 3 and
7, and its Consequences on short statements. The rest of each stands.
Supersedes: none.

## Context
The identity host limits code requests (ADR-ARCH-055 decision 4) and wrong codes (ADR-ARCH-076) per client
address, and gives that address to Siteverify. Behind the BFF it saw one address for every web user, the BFF's
own: one signed-in account's wrong codes could refuse every web user for an hour (ADR-ARCH-076 decision 6), and
ADR-ARCH-059 decision 8 held back every code request until the browser's address arrived "from a source the
identity host can authenticate, never from a header a client can set".

- The BFF calls the identity host by its public name, so through the public ingress, and may run as two
  containers during a rolling update. It has no fixed network position the host could trust.
- Next.js gives a Route Handler no socket, and fills `X-Forwarded-For` with the peer's address when the request
  has none: the header alone does not show that a proxy wrote it.
- `POST /bff/sign-in` is anonymous and keeps a row in the BFF's store, with no limit.
- ADR-ARCH-084 decision 3 left one gap: a double quote the visitor never closes hides the edge's value from
  ASP.NET Core, which then reads neither the address nor the scheme.

## Decision
1. **The BFF proves the browser's address, and the identity host requires the proof of every web session.**
   - *Reading it.* The web server keeps, for the time of each request, the peer of its socket and the
     `X-Forwarded-For` lines as received, from Node.js's diagnostics channel `http.server.request.start`,
     subscribed in `src/instrumentation.ts`. The browser's address is the text after the last comma of the last
     line, one bare IP address, and only from the peer `WEB_KNOWN_PROXY`. An IPv4 address mapped to IPv6 is that
     IPv4 address.
   - *Without it.* Nothing is forwarded to the identity host, a refresh included: 503. With `WEB_KNOWN_PROXY`
     missing or invalid: 500, the setting named in the log. It is read when first needed, not at start. `next dev`
     alone does without it, and takes the socket's peer.
   - *Proving it.* Every request the BFF sends to the identity host's `/api/v1` carries
     `X-SaasBtp-Client-Address`: a JWT signed ES256 with the key of `saasbtp-web`, `typ` `client-address+jwt`,
     `iss` `saasbtp-web`, `aud` the host's issuer, `client_address`, `ath` the SHA-256 of the access token sent
     with it (as RFC 9449 §4.2 defines it), and 60 seconds between `iat` and `exp`. It is signed once the
     request's body is read. A proof header the browser sends is never forwarded.
   - *Checking it.* The host's session check (ADR-ARCH-057 decision 4) also reads the session's client. For
     `saasbtp-web`, exactly one valid proof of at most 2 KB is required, with 30 seconds of clock skew: its
     address becomes the request's before any handler runs. Anything else is a bare 401, the reason logged
     without a value. For any other client, and on anonymous endpoints, the header is not read.
   - So no route that takes a contact code sees the BFF's address, even while a key is rotated. The BFF
     forwards `me/codes`. It still refuses `sign-in`, which carries no session and so no proof.
   - *Signing out.* Without the address or the key, the identity host is asked nothing: the BFF's session ends
     and the cookies are cleared, and the answer says `unconfirmed`.
2. **One address may start 200 sign-ins at once, then one every 18 seconds, and at most 20,000 are in progress.**
   - *The count.* A table of its own, `sign_in_starts`, holds one instant per bucket, at most 65,536 rows, never
     evicted. The bucket is the first 16 bits of an HMAC-SHA256 of the address, under a key derived by
     HKDF-SHA256 from the BFF's private key: the file holds no address, and nobody without the key can choose an
     address that shares another's bucket. Each start adds 18 seconds to that instant, or to now if later, and is
     admitted only up to one hour ahead: at most 400 in any hour. Two addresses in one bucket are refused
     sooner, never later. An instant further ahead than that hour, which only a clock set back leaves, is brought
     back to it, so that nobody waits for the clock to catch up.
   - *The bound.* `startLogin` marks the rows it keeps (`logins.is_transaction`), and removes the oldest marked
     rows above the bound. It never removes the row of a later step, whose tokens are already obtained.
   - *One transaction.* The count, the sweep of at most 1,000 expired rows, the removal and the insert are one
     `begin immediate`, with nothing awaited and the row encrypted before it. A fault undoes all of it: 503, no
     cookie. The other steps' sweep is limited to 1,000 rows too.
   - *The refusal.* 429 with `Retry-After`, from 1 to 18 seconds, nothing kept and no cookie.
   - **No measure of traffic backs 200 and 20,000.** 200 is twice the code requests ADR-ARCH-055 grants an
     address, itself set for many people behind one address; 20,000 keeps the file to some megabytes and an
     ordinary start to some milliseconds. People refused in ordinary use, or sign-ins evicted while in progress,
     would change them.
   - **What these limits do not promise.** The bound covers marked rows only: those the former release writes
     during a rolling update are neither counted nor removed, and expire within the hour. The count is shared
     only by containers that hold the same key: a rotation of the BFF's key starts it again. The web
     application is therefore exposed to the Internet only when every running container has this release.
3. **Only the text after the last comma of `X-Forwarded-For` reaches the Forwarded Headers Middleware.** When
   `ClientAddress__KnownProxy` is set, the identity host replaces the header, when present, with that text of its
   last line, trimmed, with no reading of quotes. The middleware does the rest as before: the known proxy, one
   value, `X-Forwarded-Proto`.
   - An unclosed quote therefore hides nothing: the visitor's address and the request's scheme are both read.
     The test that asserted the gap is replaced by the opposite assertion, since the gap is closed.
   - A last value that is there and is not an address still leaves the proxy's address and the scheme unread.
     An empty one (a trailing comma) leaves the proxy's address, and the scheme is read. In no case is an earlier
     value used: it is the visitor's (ADR-ARCH-084 decision 1).
4. **Two behaviours of the BFF, already in place, recorded here** (ADR-ARCH-064 decisions 3 and 7).
   - A new session's identifier is not only in the browser's cookie: it is kept 5 minutes in the store,
     encrypted under the login identifier, which the browser alone holds, so that the last step of a sign-in
     asked again gives the same session.
   - Forwarding answers 401 without a session or once a refresh is refused, 503 when a refresh fails through a
     fault, and 500 when a setting is missing or invalid.

## Consequences
- The identity host must know the BFF's public key wherever the web application runs: without
  `Identity__WebClient__PublicKey`, every web request to it is a 401.
- The settings #321 gives the web application: `WEB_KNOWN_PROXY`, beside `API_BASE_URL`, `IDENTITY_BASE_URL`,
  `WEB_BASE_URL`, `SESSION_DATABASE_PATH` and the secret `IDENTITY_CLIENT_PRIVATE_KEY`. The proxy's address, as
  the web container sees it, must be fixed, and ADR-ARCH-084 decision 5's ingress settings hold for the web
  application's hostname too.
- In ADR-ARCH-064's Consequences, "every statement is a short one of its own" no longer holds for the start of a
  sign-in: it is one transaction of a few bounded statements. Measured on 2026-12-23 on a developer's machine,
  its disk included, with both tables full: 2.5 ms (median) for an ordinary start; 9 to 18 ms (median), 28 ms at
  worst, for one that sweeps the most it may, 1,000 expired rows, which only a backlog left by a flood gives. The
  test suite prints both. The server's disk was not measured.
- The diagnostics channel is experimental in Node.js, as is `AsyncLocalStorage.enterWith`. The built-server
  tests hold both: an upgrade that breaks them fails there, and a request without a context is refused, never
  counted under a wrong address.
- The proof is not bound to a method or a path, and can be used again for its 60 seconds, with the access token
  it names: whoever holds both already holds that person's session.

What reopens this decision:
- the proof does not reach the identity host on staging, or the ingress challenges the web server's calls: carry
  them on an internal base URL, apart from the issuer, with the same proof;
- the built server stops giving the socket's peer, or the web application's ingress no longer has one fixed
  proxy address;
- a hop after the edge appends or rewrites a value, or the edge's value is found not last, not bare, or not after
  a comma;
- people who share an address are refused in ordinary use;
- a flood from many addresses, an IPv6 client rotating within its prefix included, evicts sign-ins in progress:
  add a limit at the edge, or count per prefix;
- a start takes tens of milliseconds on the server's disk, as the largest sweep already can;
- the web application runs on several servers.

## Alternatives considered
- **Counting a request without a valid proof as before.** Rejected: after a key mismatch, tokens already held
  would be counted under the BFF's address for up to 10 minutes.
- **The last `X-Forwarded-For` value, whoever the peer is.** Rejected: another container on the same network
  could choose the address (ADR-ARCH-084 decision 2).
- **A shared secret beside a plain header.** Rejected: one more long-lived secret, in two projects, whose holder
  chooses addresses until it is rotated.
- **Trusting the web container's address, or mutual TLS.** Rejected: a fixed container address prevents the
  rolling updates ADR-ARCH-064 relies on; mutual TLS adds an origin and certificates to renew.
- **The transaction rows as the count.** Rejected: evicting an address's rows would give it its starts back.
- **A history of live addresses, closed or evicting when full.** Rejected: 20,000 addresses, which one IPv6
  client has, would close sign-in to newcomers, or release the address that was refused.
- **A count in memory.** Rejected: lost at each deployment, doubled during a rolling update.
- **Our own reader in place of the Forwarded Headers Middleware.** Rejected: the known proxy's check and the
  address forms would be ours to keep right.

## References
Read on 2026-12-23:
- Cloudflare, "Cloudflare HTTP headers": https://developers.cloudflare.com/fundamentals/reference/http-headers/.
- Coolify, "Rolling Updates": https://coolify.io/docs/knowledge-base/rolling-updates.
- Traefik, "EntryPoints": https://doc.traefik.io/traefik/reference/install-configuration/entrypoints/.
- Node.js v24: https://nodejs.org/docs/latest-v24.x/api/diagnostics_channel.html;
  https://nodejs.org/docs/latest-v24.x/api/async_context.html; https://nodejs.org/docs/latest-v24.x/api/sqlite.html.
- RFC 9449 §4.2 (`ath`): https://www.rfc-editor.org/rfc/rfc9449#section-4.2.
