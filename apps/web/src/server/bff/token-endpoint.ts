import "server-only";

import { randomUUID, sign } from "node:crypto";

import { readSignInConfig, type SignInConfig } from "../config";
import type { AccessToken } from "../session/store";

// The BFF's own calls to the identity host's token endpoint (BP-002 contract.md §3.1, ADR-ARCH-059
// decision 6). They are written here and not generated: OpenIddict's endpoints are not in the
// identity host's OpenAPI document. Each is authenticated with `private_key_jwt`.
//
// The log holds the grant, the status and the OAuth error code only: never a token, a code, the
// verifier, the assertion, the key, nor the answer's own text.

export const CLIENT_ID = "saasbtp-web";

const ASSERTION_TYPE = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";
const ASSERTION_LIFETIME_S = 60;
const TIMEOUT_MS = 8000;
// The identity host answers an assertion made for another audience `invalid_grant`, as it does a
// refused grant; OpenIddict's identifier tells them apart (WebClientExchangeTests.cs).
const WRONG_AUDIENCE = /\/ID2094$/;

export type Grant = { accessToken: AccessToken; refreshToken?: string; scopes?: string[] };

/**
 * `refused`: the identity host refuses the grant itself (`invalid_grant`), so the session or the
 * code is over. `lost`: no answer of the host's that can be read, though it may have served the
 * request (no answer, a gateway's 502 or 504, a 200 cut short). `failed`: any other answer, a fault
 * of the BFF or of the host, which says nothing of the session.
 */
export type GrantFailure = { failure: "refused" | "lost" | "failed" };

export type TokenEndpoint = {
  exchange(code: string, verifier: string): Promise<Grant | GrantFailure>;
  /** Without a scope, a token for the API; with `identity`, one for the identity host. */
  refresh(refreshToken: string, scope?: "identity"): Promise<Grant | GrantFailure>;
};

export function createTokenEndpoint(
  config: SignInConfig,
  options: { fetch?: typeof fetch; now?: () => number; timeoutMs?: number } = {},
): TokenEndpoint {
  const now = options.now ?? Date.now;

  function clientAssertion(): string {
    const issuedAt = Math.floor(now() / 1000);
    const encode = (value: object) => Buffer.from(JSON.stringify(value)).toString("base64url");
    const content = [
      encode({ alg: "ES256", typ: "client-authentication+jwt" }),
      // The audience is the identity host's issuer: its origin with a trailing slash.
      encode({ iss: CLIENT_ID, sub: CLIENT_ID, aud: `${config.identityBaseUrl}/`, jti: randomUUID(), iat: issuedAt, exp: issuedAt + ASSERTION_LIFETIME_S }),
    ].join(".");
    const signature = sign("sha256", Buffer.from(content), { key: config.privateKey, dsaEncoding: "ieee-p1363" });
    return `${content}.${signature.toString("base64url")}`;
  }

  async function request(grant: Record<string, string> & { grant_type: string }): Promise<Grant | GrantFailure> {
    const sentAt = now();
    const body = new URLSearchParams({ ...grant, client_id: CLIENT_ID, client_assertion_type: ASSERTION_TYPE, client_assertion: clientAssertion() });
    let response: Response;
    let text: string;
    try {
      response = await (options.fetch ?? globalThis.fetch)(`${config.identityBaseUrl}/connect/token`, {
        method: "POST",
        headers: { "content-type": "application/x-www-form-urlencoded", accept: "application/json" },
        body: body.toString(),
        // Never followed: a 307 or a 308 would hand the assertion and the grant to another origin.
        // `manual`, so that a redirect is an answer, not a request to send again.
        redirect: "manual",
        cache: "no-store",
        signal: AbortSignal.timeout(options.timeoutMs ?? TIMEOUT_MS),
      });
      text = await response.text();
    } catch {
      console.error(`Token endpoint, ${grant.grant_type}: no answer.`);
      return { failure: "lost" };
    }

    const answer = parseObject(text);
    if (response.status === 200) {
      const granted = answer && readGrant(answer, sentAt);
      if (granted) return granted;
    }
    const error = typeof answer?.error === "string" && /^[a-z_]{1,40}$/.test(answer.error) ? answer.error : "none given";
    console.error(`Token endpoint, ${grant.grant_type}: status ${response.status}, error ${error}.`);
    const refused = response.status === 400 && error === "invalid_grant" && !WRONG_AUDIENCE.test(String(answer?.error_uri ?? ""));
    if (refused) return { failure: "refused" };
    return { failure: [200, 502, 504].includes(response.status) ? "lost" : "failed" };
  }

  return {
    exchange: (code, verifier) => request({ grant_type: "authorization_code", code, redirect_uri: config.redirectUri, code_verifier: verifier }),
    refresh: (refreshToken, scope) => request({ grant_type: "refresh_token", refresh_token: refreshToken, ...(scope && { scope }) }),
  };
}

/** The token endpoint, configured from the environment as it is when it is used. */
export function tokenEndpoint(): TokenEndpoint {
  return createTokenEndpoint(readSignInConfig());
}

function parseObject(text: string): Record<string, unknown> | undefined {
  try {
    const value: unknown = JSON.parse(text);
    return typeof value === "object" && value !== null && !Array.isArray(value) ? (value as Record<string, unknown>) : undefined;
  } catch {
    return undefined;
  }
}

/** RFC 6749 §5.1; undefined for an answer that is not one. */
function readGrant(answer: Record<string, unknown>, sentAt: number): Grant | undefined {
  const { access_token: value, token_type: type, expires_in: seconds, refresh_token: refreshToken, scope } = answer;
  if (typeof value !== "string" || value === "") return undefined;
  if (typeof type !== "string" || type.toLowerCase() !== "bearer") return undefined;
  if (typeof seconds !== "number" || !Number.isSafeInteger(seconds) || seconds <= 0) return undefined;
  if (refreshToken !== undefined && (typeof refreshToken !== "string" || refreshToken === "")) return undefined;
  if (scope !== undefined && typeof scope !== "string") return undefined;
  return {
    accessToken: { value, expiresAt: sentAt + seconds * 1000 },
    ...(refreshToken !== undefined && { refreshToken }),
    ...(scope !== undefined && { scopes: scope.split(" ") }),
  };
}
