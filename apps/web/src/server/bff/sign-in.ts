import "server-only";

import { createHash, randomBytes, timingSafeEqual } from "node:crypto";

import { type NextRequest, NextResponse } from "next/server";

import { browserAddress } from "../browser-address";
import { readSignInConfig, ServerConfigError, type SignInConfig } from "../config";
import { sessionStore } from "../session";
import { clearLoginCookie, readLoginId, readSessionId, setLoginCookie, setSessionCookie } from "../session/cookie";
import { type Session, SESSION_LIFETIME_MS, type SessionData, type SessionStore, signInBucket } from "../session/store";
import { CLIENT_ID } from "./client-jwt";
import { csrfRefusal } from "./csrf";
import { createTokenEndpoint } from "./token-endpoint";

// The web application's sign-in (BP-002 TSK-2, contract.md §3.1, ADR-ARCH-059 decision 6), in three
// steps, each a Route Handler:
//
//   1. POST /bff/sign-in           draws the login transaction and gives the authorization URL;
//   2. GET  /bff/sign-in/callback  the redirect URI: checks `state`, exchanges the code;
//   3. GET  /bff/sign-in/complete  creates the session and sets its cookie.
//
// Between 2 and 3 the browser renders /sign-in/complete, which navigates to 3 by itself: the session
// cookie is set by a same-site navigation, where a redirect from 2 would continue the cross-site one
// that began at the identity host. Whatever a step holds stays in the store; the login cookie
// carries the identifier of its row, which serves once; the last step, asked again within 5 minutes,
// gives the same session. That cookie outlives its row, so that a last step asked too late is known
// for one, and never answered with a session the browser holds from someone else.

const SCOPES = ["offline_access", "api", "identity"];
/** Long enough for a code asked again on the sign-in pages, and for the creation of an account. */
const TRANSACTION_MS = 60 * 60 * 1000;
const TOKENS_MS = 5 * 60 * 1000;

const FAILED = "/sign-in?issue=failed";

type Transaction = { state: string; verifier: string };
type Completed = { sessionId: string };
type Context = { config: SignInConfig; store: SessionStore };

const random = () => randomBytes(32).toString("base64url");

/**
 * Runs a step with its configuration and store. A setting refused is a 500, named in the log; any other
 * fault, a store that cannot be read among them, is answered by `fault`.
 */
async function step(run: (context: Context) => Response | Promise<Response>, fault: (config: SignInConfig) => Response): Promise<Response> {
  let config: SignInConfig | undefined;
  let response: Response;
  try {
    config = readSignInConfig();
    response = await run({ config, store: sessionStore() });
  } catch (error) {
    console.error(`Sign-in: ${error instanceof Error ? error.message : "failed"}`);
    response = config && !(error instanceof ServerConfigError) ? fault(config) : new Response(null, { status: 500 });
  }
  response.headers.set("cache-control", "no-store");
  return response;
}

/** To a path of this application, on its configured origin: never on the Host a request names. */
function redirect(config: SignInConfig, path: string): NextResponse {
  return NextResponse.redirect(new URL(path, config.webBaseUrl), 303);
}

function failed(config: SignInConfig): NextResponse {
  const response = redirect(config, FAILED);
  clearLoginCookie(response);
  return response;
}

/**
 * 429 past the number of sign-ins one address may start, `Retry-After` in seconds; 503 when the browser's
 * address is not known, or the store fails: in each case nothing is kept and no cookie is set
 * (ADR-ARCH-086 decision 2).
 */
export async function startSignIn(request: NextRequest): Promise<Response> {
  const refusal = csrfRefusal(request);
  if (refusal) return refusal;
  return step(
    ({ config, store }) => {
      const address = browserAddress();
      if (address === undefined) return new Response(null, { status: 503 });
      const transaction: Transaction = { state: random(), verifier: random() };
      const started = store.startLogin(transaction, TRANSACTION_MS, signInBucket(address, config.privateKey));
      if ("retryAfterMs" in started) {
        return new Response(null, { status: 429, headers: { "retry-after": String(Math.ceil(started.retryAfterMs / 1000)) } });
      }
      const url = new URL("/connect/authorize", config.identityBaseUrl);
      url.search = new URLSearchParams({
        response_type: "code",
        client_id: CLIENT_ID,
        redirect_uri: config.redirectUri,
        scope: SCOPES.join(" "),
        state: transaction.state,
        code_challenge: createHash("sha256").update(transaction.verifier).digest("base64url"),
        code_challenge_method: "S256",
      }).toString();
      const response = NextResponse.json({ authorizationUrl: url.href });
      setLoginCookie(response, started.id, TRANSACTION_MS);
      return response;
    },
    () => new Response(null, { status: 503 }),
  );
}

export async function finishCallback(request: NextRequest): Promise<Response> {
  const loginId = readLoginId(request);
  const answer = new URL(request.url).searchParams;
  return step(async ({ config, store }) => {
    // Taken whatever the answer holds: a transaction serves one callback. A forged callback can
    // therefore cancel a sign-in in progress, and nothing more.
    const transaction = loginId === undefined ? undefined : (store.takeLogin("transaction", loginId) as Transaction | undefined);
    const code = answer.get("code");
    if (!transaction || !sameText(answer.get("state"), transaction.state) || answer.has("error") || !code) return failed(config);

    const grant = await createTokenEndpoint(config).exchange(code, transaction.verifier);
    if ("failure" in grant || grant.refreshToken === undefined) return failed(config);
    const scopes = new Set(grant.scopes);
    if (scopes.size !== SCOPES.length || !SCOPES.every((scope) => scopes.has(scope))) {
      console.error("Sign-in: the exchange did not grant the scopes requested.");
      return failed(config);
    }

    const tokens: SessionData = { api: grant.accessToken, refreshToken: grant.refreshToken };
    const response = redirect(config, "/sign-in/complete");
    // For as long as any session the browser holds now.
    setLoginCookie(response, store.createLogin("tokens", tokens, TOKENS_MS), SESSION_LIFETIME_MS);
    return response;
  }, failed);
}

export async function completeSignIn(request: NextRequest): Promise<Response> {
  const loginId = readLoginId(request);
  const formerId = readSessionId(request);
  return step(({ config, store }) => {
    const done = (session?: Session) => {
      const response = redirect(config, "/");
      if (session) setSessionCookie(response, session);
      clearLoginCookie(response);
      return response;
    };

    // Asked again after its answer came, which cleared the login cookie: the session is there already.
    if (loginId === undefined) return formerId !== undefined && store.read(formerId) ? done() : failed(config);

    const tokens = store.takeLogin("tokens", loginId) as SessionData | undefined;
    if (!tokens) {
      // Asked again before: the person followed the page's link, or reloaded. Otherwise the sign-in has
      // expired, and the session the browser may still hold can be someone else's.
      const completed = store.readLogin("completed", loginId) as Completed | undefined;
      const session = completed && store.read(completed.sessionId);
      return session ? done(session) : failed(config);
    }

    const session = store.create(tokens);
    // The person is signed in from here: what follows fails without a consequence for them.
    try {
      store.createLogin("completed", { sessionId: session.id } satisfies Completed, TOKENS_MS, loginId);
      // A person signing in again: the browser no longer names the former session.
      if (formerId !== undefined) store.delete(formerId);
    } catch (error) {
      console.error(`Sign-in: ${error instanceof Error ? error.message : "former session not deleted"}`);
    }
    return done(session);
  }, failed);
}

/** Compared in constant time, by their digests, so that the lengths may differ. */
function sameText(given: string | null, expected: string): boolean {
  const digest = (text: string) => createHash("sha256").update(text).digest();
  return given !== null && timingSafeEqual(digest(given), digest(expected));
}
