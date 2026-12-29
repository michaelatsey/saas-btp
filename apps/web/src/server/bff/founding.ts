import "server-only";

import { createHash } from "node:crypto";

import type { NextRequest } from "next/server";

import { FOUNDING_END_MS } from "../browser-address";
import type { ServerClients } from "../clients";
import { ServerConfigError } from "../config";
import { BUSY_TIMEOUT_MS, type Session, type SessionStore } from "../session/store";
import { csrfRefusal } from "./csrf";
import { answer, destination, fault, relay, sessionTokens, wholeBody } from "./forward";
import { type FoundingRefresh, refreshForFounding } from "./refresh";
import type { TokenEndpoint } from "./token-endpoint";
import { uuidV7 } from "./uuid-v7";

// The founding of a company (BP-001 contract.md §6, ADR-ARCH-090 points 2 and 6): sent only for the
// account that asked it, with a token refreshed for that very request. The API accepts a founding token
// issued at most 60 s before; a token cannot be issued before it is asked for, so the time since this
// request's own refresh, on one monotonic clock, bounds its age without comparing two clocks.
//
// The log holds fixed sentences only: never a token, a name, nor the account's identifier.

/** Past this time since the answered refresh was sent, its token is not sent: 30 s are left for its transit. */
const TOKEN_AGE_MS = 30_000;
/** From this time since the request arrived, nothing is sent: the page stops waiting at 35 s. */
const REQUEST_AGE_MS = 21_000;
const API_WAIT_MS = 10_000;

/** The answer to an `author` that is not the session's: no answer of the API, nor any other of this route, is a 412. */
export const ANOTHER_AUTHOR = 412;

const AUTHOR_LABEL = "saasbtp-web founding author v1";

export type CallerDependencies = {
  /** The store, opened if need be; `waitMs` is what is left to wait for its lock then. */
  store: (waitMs?: () => number) => SessionStore;
  sessionId: (request: NextRequest) => string | undefined;
};

export type FoundingDependencies = CallerDependencies & {
  clients: ServerClients;
  tokens: () => TokenEndpoint;
  /** When the server received the request, on the monotonic clock; undefined when it is not known. */
  arrivedAt: () => number | undefined;
  /** The process's monotonic clock, in milliseconds: `performance.now`, unless a test gives its own. */
  monotonic?: () => number;
};

export type Account = { id: string; author: string };

/**
 * The account of a session and its `author`, the one thing about the account that a page may hold: a digest
 * of its identifier. The identifier is the `sub` of the access token, which is signed and not encrypted
 * (ADR-ARCH-044 decision 1) and came from the identity host itself; an expired one still names the account.
 */
function accountOf(session: Session): Account | undefined {
  try {
    const payload: unknown = JSON.parse(Buffer.from(session.data.api?.value.split(".")[1] ?? "", "base64url").toString("utf8"));
    const id = (payload as { sub?: unknown } | null)?.sub;
    if (typeof id !== "string" || id === "") return undefined;
    return { id, author: createHash("sha256").update(`${AUTHOR_LABEL}\n${id}`).digest("base64url") };
  } catch {
    return undefined;
  }
}

/**
 * The session the request names and its account, or the answer that says why there is none. `waitMs`, when
 * given, is asked again before each wait for the store's lock.
 */
export function signedIn(request: NextRequest, deps: CallerDependencies, waitMs?: () => number): { session: Session; account: Account } | Response {
  // Outside the `try`: while it builds, Next.js runs a GET handler and stops it here, at the first read of the
  // request, by an exception of its own.
  const id = deps.sessionId(request);
  let session: Session | undefined;
  try {
    if (id !== undefined) {
      const store = deps.store(waitMs);
      session = store.read(id, waitMs?.());
    }
  } catch {
    console.error("Founding: the session could not be read.");
    return answer(503);
  }
  if (!session) return answer(401);
  const account = accountOf(session);
  if (account) return { session, account };
  console.error("Founding: the session's token names no account.");
  return answer(503);
}

function notSent(reason: string): Response {
  console.error(`Founding not sent: ${reason}.`);
  return answer(503);
}

/** Whether a founding may still be sent: both times are measured on the monotonic clock. */
export function inTime(now: number, { arrivedAt, askedAt }: { arrivedAt: number; askedAt: number }): boolean {
  return now - askedAt <= TOKEN_AGE_MS && now - arrivedAt < REQUEST_AGE_MS;
}

type Name = string | null | undefined;
type Asked = { author: string; founding: { organizationId: string; organizationName: Name; workspaceName: Name } };

/** The JSON object a request's body holds, undefined when it holds none. */
export function jsonObject(body: ArrayBuffer): Record<string, unknown> | undefined {
  try {
    const value: unknown = JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(body));
    return typeof value === "object" && value !== null ? (value as Record<string, unknown>) : undefined;
  } catch {
    return undefined;
  }
}

/**
 * What the page asks, undefined when it is not that. A name that is null or absent goes on as it is, as one
 * empty or too long: the API refuses each on its field (contract.md §2).
 */
function readAsked(body: ArrayBuffer): Asked | undefined {
  const { author, organizationId, organizationName, workspaceName } = jsonObject(body) ?? {};
  const isName = (name: unknown): name is Name => name === undefined || name === null || typeof name === "string";
  if (typeof author !== "string" || typeof organizationId !== "string" || !isName(organizationName) || !isName(workspaceName)) return undefined;
  return { author, founding: { organizationId, organizationName, workspaceName } };
}

/** `GET /bff/founding/author`: who is signed in, as a founding page compares it. Refreshes nothing. */
export function foundingAuthor(request: NextRequest, deps: CallerDependencies): Response {
  const found = signedIn(request, deps);
  if (found instanceof Response) return found;
  return Response.json({ author: found.account.author }, { headers: { "cache-control": "no-store" } });
}

/** `POST /bff/founding`, in the order of ADR-ARCH-090 point 6. */
export async function found(request: NextRequest, deps: FoundingDependencies): Promise<Response> {
  const monotonic = deps.monotonic ?? (() => performance.now());
  const refusal = csrfRefusal(request);
  if (refusal) return refusal;
  const arrivedAt = deps.arrivedAt();
  if (arrivedAt === undefined) return notSent("the time the request arrived is not known");
  // The route ends within `FOUNDING_END_MS`, so each wait for the store's lock takes only what is left of it.
  const storeWaitMs = () => Math.min(BUSY_TIMEOUT_MS, Math.max(0, arrivedAt + FOUNDING_END_MS - monotonic()));

  let body: ArrayBuffer | undefined;
  try {
    body = await wholeBody(request);
  } catch {
    return answer(400);
  }
  if (!body) return answer(413);
  const asked = readAsked(body);
  if (!asked) return answer(400);
  const caller = signedIn(request, deps, storeWaitMs);
  if (caller instanceof Response) return caller;
  const { session, account } = caller;
  if (asked.author !== account.author) return answer(ANOTHER_AUTHOR);

  const url = destination("api", ["organizations"], "", deps.clients);
  if (!url) return notSent("the API's address is not usable");

  let refreshed: FoundingRefresh;
  try {
    refreshed = await refreshForFounding(session, {
      store: deps.store(storeWaitMs),
      tokens: deps.tokens,
      monotonic,
      stillWanted: () => monotonic() - arrivedAt < REQUEST_AGE_MS,
      storeWaitMs,
    });
  } catch (error) {
    return error instanceof ServerConfigError ? fault(error, "Founding not sent") : notSent("the session store failed");
  }
  if (refreshed === "ended") return answer(401);
  if ("unavailable" in refreshed) return notSent(refreshed.unavailable);
  const { data } = refreshed.session;
  if (!data.api) return notSent("the refresh gave no token");

  const init: RequestInit = {
    method: "POST",
    headers: { authorization: `Bearer ${data.api.value}`, "content-type": "application/json", accept: "application/json" },
    body: JSON.stringify({ ...asked.founding, replacementId: uuidV7() }),
    redirect: "error",
    cache: "no-store",
  };
  const fetchImpl = deps.clients.api.getConfig().fetch ?? globalThis.fetch;
  // Nothing is awaited between this check and the sending.
  if (!inTime(monotonic(), { arrivedAt, askedAt: refreshed.askedAt })) return notSent("too much time has passed");
  try {
    // The signal bounds the reading of the answer too.
    const upstream = await fetchImpl(url.href, { ...init, signal: AbortSignal.timeout(API_WAIT_MS) });
    if (upstream.status === 401) {
      console.error("Founding: the API refused a token refreshed for it (401).");
      return answer(503);
    }
    return await relay(upstream, [...sessionTokens(refreshed.session), ...sessionTokens(session), account.id]);
  } catch {
    console.error("Founding: no answer of the API.");
    return answer(502);
  }
}
