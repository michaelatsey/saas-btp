import { AccessTokenRequest, RefreshTokenRequest } from "expo-auth-session";

// The calls to the identity host's token endpoint (BP-002 contract.md §3.1), outside the generated
// clients. expo-auth-session builds each request. It is sent here, since the library's own call has no
// limit, cannot be ended, and hides the answer's status: a request past its limit is ended before the
// next one leaves, and only the host's own refusal is read as one.
//
// The log holds the grant, the status and one of the OAuth error codes below only: never a token, a
// code, the verifier, the answer's body, nor an error of the platform, which could carry one.

export const CLIENT_ID = "saasbtp-field";
export const SCOPES = ["offline_access", "api", "identity", "sync"];

/** Two of them, one after the other, fit in the 30 s a refresh token may be used again (ADR-ARCH-044 decision 3). */
export const REQUEST_LIMIT_MS = 10_000;

export type Grant = { accessToken: string; expiresInMs: number; refreshToken: string };
/**
 * `refused`: the host refuses the grant itself, so the session or the code is over. `lost`: no usable
 * answer, though the host may have served the request. `failed`: it did not serve it.
 */
export type GrantFailure = "refused" | "lost" | "failed";
export type GrantAnswer = { grant: Grant } | { failure: GrantFailure };

/** RFC 6749 §4.1.2.1 and §5.2. Any other value is the answer's own, and is not logged. */
const ERRORS = [
  "invalid_request",
  "invalid_client",
  "invalid_grant",
  "unauthorized_client",
  "unsupported_grant_type",
  "invalid_scope",
  "access_denied",
  "server_error",
  "temporarily_unavailable",
];

type Fields = Record<string, unknown>;

function readGrant(answer: Fields): Grant | undefined {
  const { access_token: accessToken, token_type: type, expires_in: expiresIn, refresh_token: refreshToken, scope } = answer;
  if (typeof accessToken !== "string" || !accessToken) return undefined;
  if (typeof type !== "string" || type.toLowerCase() !== "bearer") return undefined;
  if (typeof expiresIn !== "number" || !(expiresIn > 0)) return undefined;
  // Every answer holds the next token of the chain: the one just used serves for 30 s more only.
  if (typeof refreshToken !== "string" || !refreshToken) return undefined;
  if (scope !== undefined && typeof scope !== "string") return undefined;
  return { accessToken, expiresInMs: expiresIn * 1000, refreshToken };
}

export function createTokenEndpoint({ identityBaseUrl, fetch: send }: { identityBaseUrl: string; fetch?: typeof fetch }) {
  /** The status and the body of the answer; undefined when none came within the limit. */
  async function answerOf(request: AccessTokenRequest | RefreshTokenRequest): Promise<{ status: number; body: Fields } | undefined> {
    const limit = new AbortController();
    let timer: ReturnType<typeof setTimeout> | undefined;
    const ended = new Promise<undefined>((resolve) => {
      timer = setTimeout(() => {
        limit.abort();
        resolve(undefined);
      }, REQUEST_LIMIT_MS);
    });
    const answered = async () => {
      const response = await (send ?? fetch)(`${identityBaseUrl}/connect/token`, {
        method: "POST",
        headers: { ...request.getHeaders(), Accept: "application/json" },
        body: new URLSearchParams(request.getQueryBody()).toString(),
        redirect: "error",
        signal: limit.signal,
      });
      const text = await response.text();
      let body: unknown;
      try {
        body = JSON.parse(text);
      } catch {
        body = undefined;
      }
      return { status: response.status, body: typeof body === "object" && body !== null ? (body as Fields) : {} };
    };
    try {
      return await Promise.race([answered().catch(() => undefined), ended]);
    } finally {
      clearTimeout(timer);
    }
  }

  async function ask(request: AccessTokenRequest | RefreshTokenRequest, accepts: (answer: Fields) => boolean): Promise<GrantAnswer> {
    const answer = await answerOf(request);
    if (!answer) {
      console.warn(`Token endpoint, ${request.grantType}: no answer.`);
      return { failure: "lost" };
    }
    const { status, body } = answer;
    const grant = status === 200 ? readGrant(body) : undefined;
    if (grant && accepts(body)) return { grant };
    const error = ERRORS.find((code) => code === body.error) ?? (body.error === undefined ? "none" : "unknown");
    console.warn(`Token endpoint, ${request.grantType}: status ${status}, error ${error}.`);
    if (status === 400 && error === "invalid_grant") return { failure: "refused" };
    return { failure: [200, 502, 504].includes(status) ? "lost" : "failed" };
  }

  return {
    /** The code's one exchange. Never asked again: a code used twice ends the session it began. */
    exchange: (code: string, verifier: string, redirectUri: string) =>
      ask(
        new AccessTokenRequest({ clientId: CLIENT_ID, code, redirectUri, extraParams: { code_verifier: verifier } }),
        // Every scope asked is needed; an answer may leave out the scopes it grants whole.
        ({ scope }) => typeof scope !== "string" || SCOPES.every((asked) => scope.split(" ").includes(asked)),
      ),
    /**
     * `scope=identity` gives the identity host's token, no scope the API's (contract.md §3.1). `sync`
     * is PowerSync's alone, through its own connector.
     */
    refresh: (refreshToken: string, target: "api" | "identity") =>
      ask(new RefreshTokenRequest({ clientId: CLIENT_ID, refreshToken, ...(target === "identity" && { scopes: ["identity"] }) }), () => true),
  };
}
