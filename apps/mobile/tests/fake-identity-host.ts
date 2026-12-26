// A fake identity host for the field sign-in's tests: the authorization and token endpoints as BP-002
// contract.md §3.1 states them for `saasbtp-field`, and one person endpoint, used as a `fetch`. It is
// stricter than the real host where that shows a defect: a refresh token used twice ends its session at
// once unless a leeway is given, so two refreshes that overlap fail a test. Never shipped.
import { createHash, randomBytes } from "node:crypto";

const CLIENT_ID = "saasbtp-field";
const SCOPES = ["api", "identity", "offline_access", "sync"];

const random = (prefix: string) => `${prefix}-${randomBytes(24).toString("base64url")}`;
const json = (status: number, body: unknown) =>
  new Response(JSON.stringify(body), { status, headers: { "content-type": "application/json" } });

export type TokenRequest = { grant: string | null; scope: string | null; signal?: AbortSignal | null };
/** What the next token request does instead: `proceed` runs the host's own answer. */
export type Interceptor = (proceed: () => Response) => Response | Promise<Response>;

type Options = { origin: string; redirectUri: string; now?: () => number; leewayMs?: number };

export function createFakeIdentityHost({ origin, redirectUri, now = Date.now, leewayMs = 0 }: Options) {
  const codes = new Map<string, { challenge: string; sid?: string }>();
  const refreshTokens = new Map<string, { sid: string; usedAt?: number }>();
  const accessTokens = new Map<string, { audience: string; sid: string; expiresAt: number }>();
  const ended = new Set<string>();
  const tokenRequests: TokenRequest[] = [];
  const personRequests: { url: string; status: number }[] = [];
  /** Every secret issued, for the tests that look for one where it must not be. */
  const issued: string[] = [];
  const interceptors: Interceptor[] = [];
  let inFlight = 0;
  let maxInFlight = 0;

  function issue(sid: string, audience: string, scope?: string) {
    const access = random(`access-${audience}`);
    const refresh = random("refresh");
    accessTokens.set(access, { audience, sid, expiresAt: now() + 600_000 });
    refreshTokens.set(refresh, { sid });
    issued.push(access, refresh);
    return json(200, { access_token: access, token_type: "Bearer", expires_in: 600, refresh_token: refresh, ...(scope && { scope }) });
  }

  function token(form: URLSearchParams): Response {
    if (form.get("client_id") !== CLIENT_ID) return json(401, { error: "invalid_client" });
    if (form.get("grant_type") === "authorization_code") {
      const code = codes.get(form.get("code") ?? "");
      const challenge = createHash("sha256").update(form.get("code_verifier") ?? "").digest("base64url");
      if (!code || code.challenge !== challenge || form.get("redirect_uri") !== redirectUri) return json(400, { error: "invalid_grant" });
      if (code.sid) {
        // A code used twice ends the session its first exchange began.
        ended.add(code.sid);
        return json(400, { error: "invalid_grant" });
      }
      code.sid = random("sid");
      return issue(code.sid, "api", SCOPES.join(" "));
    }
    if (form.get("grant_type") === "refresh_token") {
      const row = refreshTokens.get(form.get("refresh_token") ?? "");
      if (!row || ended.has(row.sid)) return json(400, { error: "invalid_grant" });
      if (row.usedAt !== undefined && now() - row.usedAt >= leewayMs) {
        ended.add(row.sid);
        return json(400, { error: "invalid_grant" });
      }
      row.usedAt ??= now();
      return issue(row.sid, form.get("scope") ?? "api");
    }
    return json(400, { error: "unsupported_grant_type" });
  }

  /** The sign-in pages gone through: the address the browser is sent back to. */
  function authorize(address: string): string {
    const url = new URL(address);
    const p = url.searchParams;
    const valid =
      `${url.origin}${url.pathname}` === `${origin}/connect/authorize` &&
      p.get("response_type") === "code" &&
      p.get("client_id") === CLIENT_ID &&
      p.get("redirect_uri") === redirectUri &&
      p.get("code_challenge_method") === "S256" &&
      /^[A-Za-z0-9_-]{43}$/.test(p.get("code_challenge") ?? "") &&
      (p.get("state") ?? "").length >= 32 &&
      (p.get("scope") ?? "").split(" ").sort().join(" ") === SCOPES.join(" ");
    if (!valid) throw new Error("The fake identity host refuses this authorization request.");
    const code = random("code");
    issued.push(code);
    codes.set(code, { challenge: p.get("code_challenge")! });
    return `${redirectUri}?${new URLSearchParams({ code, state: p.get("state")!, iss: `${origin}/` })}`;
  }

  const fetchImpl = (async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = typeof input === "object" && "url" in input ? input : undefined;
    const url = request ? request.url : String(input);
    if (url === `${origin}/connect/token`) {
      const form = new URLSearchParams(String(init?.body));
      tokenRequests.push({ grant: form.get("grant_type"), scope: form.get("scope"), signal: init?.signal });
      maxInFlight = Math.max(maxInFlight, ++inFlight);
      try {
        // Another request can start here, were they not made one after the other.
        await Promise.resolve();
        const interceptor = interceptors.shift();
        return await (interceptor ? interceptor(() => token(form)) : token(form));
      } finally {
        inFlight--;
      }
    }
    const bearer = (request?.headers.get("authorization") ?? "").replace(/^Bearer /, "");
    const row = accessTokens.get(bearer);
    const accepted = row?.audience === "identity" && row.expiresAt > now() && !ended.has(row.sid);
    personRequests.push({ url, status: accepted ? 200 : 401 });
    return accepted ? json(200, { contacts: [] }) : json(401, {});
  }) as typeof fetch;

  return {
    fetch: fetchImpl,
    authorize,
    issued,
    interceptors,
    tokenRequests,
    personRequests,
    /** Ends every session, as another device's "end the other sessions" does. */
    endSessions: () => refreshTokens.forEach(({ sid }) => ended.add(sid)),
    maxInFlight: () => maxInFlight,
  };
}

/** A secure store in memory, with the faults the platform's can have. */
export function createMemoryStore() {
  const values = new Map<string, string>();
  const faults = { reads: 0, writes: 0, deletions: 0 };
  const fault = (kind: keyof typeof faults) => {
    if (faults[kind] > 0) {
      faults[kind]--;
      throw new Error(`The secure store refuses (${kind}).`);
    }
  };
  return {
    values,
    faults,
    getItemAsync: async (key: string) => {
      fault("reads");
      return values.get(key) ?? null;
    },
    setItemAsync: async (key: string, value: string) => {
      fault("writes");
      values.set(key, value);
    },
    deleteItemAsync: async (key: string) => {
      fault("deletions");
      values.delete(key);
    },
  };
}
