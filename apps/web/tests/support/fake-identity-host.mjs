// A fake identity host for the web sign-in's tests: the authorization and token endpoints as BP-002
// contract.md §3.1 states them for `saasbtp-web`, one person endpoint, and the two that end sessions
// (§3.2). Every session it begins is the same person's. The unit tests use it as a `fetch` (`asFetch`), the screen tests over HTTP (e2e/stub-api.mjs). It is stricter than the real
// host where that shows a defect: a refresh token used twice ends its session at once unless a
// leeway is given, so two refreshes that overlap fail a test. Never part of the application.
import { createHash, createPublicKey, randomBytes, verify } from "node:crypto";

const CLIENT_ID = "saasbtp-web";
const ASSERTION_TYPE = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";
const ERRORS = "https://documentation.openiddict.com/errors/";
const ALLOWED_SCOPES = new Set(["offline_access", "api", "identity"]);

const random = (prefix) => `${prefix}-${randomBytes(24).toString("base64url")}`;
const json = (status, body, headers = {}) => ({ status, headers: { "content-type": "application/json", ...headers }, body: JSON.stringify(body) });
const oauthError = (status, error, id) => json(status, { error, ...(id && { error_uri: ERRORS + id }) });

/**
 * @param {{ origin: string, publicKey: string, redirectUri: string, now?: () => number, leewayMs?: number }} options
 *   `origin`: the host's own; its issuer is the origin with a trailing slash. `publicKey`: SPKI PEM.
 */
export function createFakeIdentityHost({ origin, publicKey, redirectUri, now = Date.now, leewayMs = 0 }) {
  const issuer = `${origin}/`;
  const key = createPublicKey(publicKey);
  const codes = new Map();
  const refreshTokens = new Map();
  const accessTokens = new Map();
  const ended = new Set();
  const jtis = new Set();
  /** Every request the token endpoint answered normally. @type {{ grant: string | null, scope: string | null, status: number }[]} */
  const tokenRequests = [];
  /** Every secret issued, for the tests that look for one where it must not be. @type {string[]} */
  const issued = [];
  /** What the next token requests do instead, in order. @type {((proceed: () => any) => any)[]} */
  const interceptors = [];
  let grantedScope = null;
  let inFlight = 0;
  let maxInFlight = 0;

  function assertionError(form) {
    if (form.get("client_id") !== CLIENT_ID || form.get("client_assertion_type") !== ASSERTION_TYPE) return oauthError(401, "invalid_client");
    const [head, payload, signature, extra] = (form.get("client_assertion") ?? "").split(".");
    let header, claims;
    try {
      header = JSON.parse(Buffer.from(head, "base64url").toString());
      claims = JSON.parse(Buffer.from(payload, "base64url").toString());
    } catch {
      return oauthError(401, "invalid_client");
    }
    const signed =
      extra === undefined && verify("sha256", Buffer.from(`${head}.${payload}`), { key, dsaEncoding: "ieee-p1363" }, Buffer.from(signature ?? "", "base64url"));
    const at = now() / 1000;
    if (!signed || header.alg !== "ES256" || header.typ !== "client-authentication+jwt") return oauthError(401, "invalid_client");
    if (claims.iss !== CLIENT_ID || claims.sub !== CLIENT_ID || !(claims.exp > at) || claims.exp > at + 600) return oauthError(401, "invalid_client");
    if (typeof claims.jti !== "string" || jtis.has(claims.jti)) return oauthError(401, "invalid_client");
    jtis.add(claims.jti);
    // As the real host answers (WebClientExchangeTests.cs): another audience is `invalid_grant`.
    if (claims.aud !== issuer) return oauthError(400, "invalid_grant", "ID2094");
    return undefined;
  }

  function issue(sid, audience, scope) {
    const access = random(`access-${audience}`);
    const refresh = random("refresh");
    accessTokens.set(access, { audience, sid, expiresAt: now() + 600_000 });
    refreshTokens.set(refresh, { sid, usedAt: undefined });
    issued.push(access, refresh);
    return json(200, { access_token: access, token_type: "Bearer", expires_in: 600, refresh_token: refresh, ...(scope && { scope }) });
  }

  function token(form) {
    const refused = assertionError(form);
    if (refused) return refused;
    if (form.get("grant_type") === "authorization_code") {
      const code = codes.get(form.get("code"));
      codes.delete(form.get("code"));
      const challenge = createHash("sha256").update(form.get("code_verifier") ?? "").digest("base64url");
      if (!code || code.challenge !== challenge || form.get("redirect_uri") !== redirectUri) return oauthError(400, "invalid_grant");
      return issue(random("sid"), "api", grantedScope ?? code.scope);
    }
    if (form.get("grant_type") === "refresh_token") {
      const row = refreshTokens.get(form.get("refresh_token"));
      if (!row || ended.has(row.sid)) return oauthError(400, "invalid_grant");
      if (row.usedAt !== undefined && now() - row.usedAt >= leewayMs) {
        ended.add(row.sid);
        return oauthError(400, "invalid_grant");
      }
      row.usedAt ??= now();
      const scope = form.get("scope");
      if (scope !== null && scope !== "identity") return oauthError(400, "invalid_scope");
      return issue(row.sid, scope ?? "api", scope === null ? "offline_access api identity" : undefined);
    }
    return oauthError(400, "unsupported_grant_type");
  }

  function authorize(url) {
    const p = url.searchParams;
    const scopes = (p.get("scope") ?? "").split(" ");
    const valid =
      p.get("response_type") === "code" &&
      p.get("client_id") === CLIENT_ID &&
      p.get("redirect_uri") === redirectUri &&
      p.get("code_challenge_method") === "S256" &&
      /^[A-Za-z0-9_-]{43}$/.test(p.get("code_challenge") ?? "") &&
      (p.get("state") ?? "").length >= 32 &&
      scopes.every((scope) => ALLOWED_SCOPES.has(scope));
    if (!valid) return { status: 400, headers: { "content-type": "text/plain" }, body: "error:invalid_request" };
    const code = random("code");
    issued.push(code);
    codes.set(code, { challenge: p.get("code_challenge"), scope: p.get("scope") });
    const back = new URL(redirectUri);
    back.search = new URLSearchParams({ code, state: p.get("state"), iss: issuer }).toString();
    return { status: 302, headers: { location: back.href }, body: "" };
  }

  /** The session of a request's access token, when the host accepts it. */
  function caller(headers, audience) {
    const row = accessTokens.get((headers.get("authorization") ?? "").replace(/^Bearer /, ""));
    return row && row.audience === audience && row.expiresAt > now() && !ended.has(row.sid) ? row.sid : undefined;
  }

  const unauthorized = () => ({ status: 401, headers: { "www-authenticate": "Bearer" }, body: "" });

  function person(headers, audience) {
    return caller(headers, audience) === undefined ? unauthorized() : json(200, { contacts: [] });
  }

  function endSessionsOf(headers, which) {
    const sid = caller(headers, "identity");
    if (sid === undefined) return unauthorized();
    if (which === "current") ended.add(sid);
    else for (const row of refreshTokens.values()) if (row.sid !== sid) ended.add(row.sid);
    return { status: 204, headers: {}, body: "" };
  }

  /** @returns {Promise<{ status: number, headers: Record<string, string>, body: string }>} */
  async function handle({ method, url, headers, body }) {
    const parsed = new URL(url, origin);
    if (method === "GET" && parsed.pathname === "/connect/authorize") return authorize(parsed);
    if (method === "POST" && parsed.pathname === "/connect/token") {
      const form = new URLSearchParams(body);
      const proceed = () => {
        const answer = token(form);
        tokenRequests.push({ grant: form.get("grant_type"), scope: form.get("scope"), status: answer.status });
        return answer;
      };
      inFlight += 1;
      maxInFlight = Math.max(maxInFlight, inFlight);
      try {
        const intercept = interceptors.shift();
        return await (intercept ? intercept(proceed) : proceed());
      } finally {
        inFlight -= 1;
      }
    }
    if (method === "GET" && parsed.pathname === "/api/v1/me/means") return person(headers, "identity");
    if (method === "DELETE" && parsed.pathname === "/api/v1/me/sessions/current") return endSessionsOf(headers, "current");
    if (method === "DELETE" && parsed.pathname === "/api/v1/me/sessions/others") return endSessionsOf(headers, "others");
    if (method === "GET" && parsed.pathname === "/api/v1/workspaces") return person(headers, "api");
    return { status: 404, headers: {}, body: "" };
  }

  return {
    handle,
    issued,
    tokenRequests,
    /** The next token request runs `interceptor(proceed)` instead. */
    intercept: (interceptor) => void interceptors.push(interceptor),
    /** The scope the next exchanges say they granted; null for the one requested. */
    grant: (scope) => void (grantedScope = scope),
    endSessions: () => refreshTokens.forEach((row) => ended.add(row.sid)),
    sessionsEnded: () => ended.size,
    maxInFlight: () => maxInFlight,
    /** @returns {typeof fetch} */
    asFetch: () => async (input, init = {}) => {
      const request = new Request(input, init);
      const answered = handle({ method: request.method, url: request.url, headers: request.headers, body: await request.text() });
      const signal = init.signal ?? request.signal;
      const aborted = new Promise((_, reject) => signal.addEventListener("abort", () => reject(signal.reason)));
      const { status, headers, body } = await Promise.race([answered, aborted]);
      // As `fetch` does on a redirect answer, by the request's mode.
      if (status >= 300 && status < 400 && request.redirect === "error") throw new TypeError("fetch failed");
      if (status >= 300 && status < 400 && request.redirect === "follow") return createFollow(input, init, headers.location);
      return new Response(status === 204 || body === "" ? null : body, { status, headers });
    },
  };
}

/** Follows a redirect with the global `fetch`, which a test replaces to see whether it is reached. */
function createFollow(_input, init, location) {
  return globalThis.fetch(location, init);
}
