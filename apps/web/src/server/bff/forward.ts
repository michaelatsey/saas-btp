import "server-only";

import type { NextRequest } from "next/server";

import type { ServerClients } from "../clients";
import { ServerConfigError } from "../config";
import type { Session } from "../session/store";
import { CLIENT_ADDRESS_HEADER } from "./client-address-proof";
import { csrfRefusal } from "./csrf";
import type { RefreshOutcome } from "./refresh";

// The BFF's forwarding (ADR-ARCH-059 decisions 6 and 14, RFC 10017 §6.1.3.6): a request to
// `/bff/<target>/<path>` goes to `<target's base URL>/api/v1/<path>` with the session's access token
// for that target, and to nothing else. The two targets are the generated clients
// (`@saas-btp/api-client`, `@saas-btp/identity-client`): their base URL and their `fetch` are the
// whole allowlist.

export type ForwardTarget = keyof ServerClients;

export type ForwardDependencies = {
  clients: ServerClients;
  readSession: (request: NextRequest) => Session | undefined;
  /** The session with a usable token for the target, refreshed if need be (./refresh.ts). */
  freshSession: (session: Session, target: ForwardTarget) => Promise<RefreshOutcome>;
  /** The browser's address, or undefined when it is not known (../browser-address.ts). */
  browserAddress: () => string | undefined;
  /** The proof of that address for a request sent with the access token (./client-address-proof.ts). */
  proveAddress: (address: string, accessToken: string) => string;
};

const PREFIX = "/bff/";
const API_V1 = "/api/v1/";
const TARGETS: ReadonlySet<string> = new Set<ForwardTarget>(["api", "identity"]);

// Paths of the identity host the BFF never forwards, compared without regard to letter case as
// ASP.NET Core routes them. The `sign-in` requests are the identity host's sign-in pages' own, never the
// BFF's: they carry no session, so the host would count them under the BFF's address (ADR-ARCH-086).
const REFUSED_IDENTITY_PATHS: readonly (readonly string[])[] = [["sign-in"]];

// The API's operations of a founding, which goes through its own routes only (./founding.ts): the generic
// forward would check neither its author nor its token's age (ADR-ARCH-090). Compared in the same way.
const REFUSED_API_POSTS: readonly string[] = ["organizations", "founding-references"];

const REQUEST_HEADERS = ["content-type", "accept"];
// Next.js buffers a request's body for the proxy up to `proxyClientMaxBodySize`, 10 MiB by default,
// and past it hands the Route Handler the first 10 MiB without an error (its proxyClientMaxBodySize
// guide). A body that reaches it, or does not match its Content-Length, may have been cut short: it
// is refused 413 rather than forwarded.
export const PROXY_BODY_LIMIT = 10 * 1024 * 1024;
const JSON_TYPES = new Set(["application/json", "application/problem+json"]);

export function answer(status: number): Response {
  return new Response(null, { status, headers: { "cache-control": "no-store" } });
}

// ASP.NET Core compares route literals ignoring case, which maps letters by their upper case: `ſ`
// (U+017F) matches `S` and `ı` (U+0131) matches `I`, although neither lowers to ASCII. A segment is
// compared by its lower case and by its upper case.
function sameLiteral(segment: string | undefined, literal: string): boolean {
  return segment !== undefined && (segment.toLowerCase() === literal || segment.toUpperCase() === literal.toUpperCase());
}

function refusedIdentityPath(segments: readonly string[]): boolean {
  return REFUSED_IDENTITY_PATHS.some((refused) => refused.every((part, index) => sameLiteral(segments[index], part)));
}

function refusedApiPost(method: string, segments: readonly string[]): boolean {
  return method.toUpperCase() === "POST" && segments.length === 1 && REFUSED_API_POSTS.some((literal) => sameLiteral(segments[0], literal));
}

/** The request's whole body, or undefined when it may have been cut short (`PROXY_BODY_LIMIT`). */
export async function wholeBody(request: NextRequest): Promise<ArrayBuffer | undefined> {
  const body = await request.arrayBuffer();
  const declared = request.headers.get("content-length");
  return body.byteLength >= PROXY_BODY_LIMIT || (declared !== null && Number(declared) !== body.byteLength) ? undefined : body;
}

/**
 * The destination for the decoded path segments, or undefined if they could leave the target's
 * `/api/v1`: a segment that is empty, `.` or `..`, or holds `/` or `\`. The URL is built by the
 * target's generated client, then parsed and checked against that client's base URL.
 */
export function destination(target: ForwardTarget, segments: readonly string[], search: string, clients: ServerClients): URL | undefined {
  if (segments.length === 0) return undefined;
  if (segments.some((s) => s === "" || s === "." || s === ".." || s.includes("/") || s.includes("\\"))) return undefined;
  const client = clients[target];
  const path = API_V1 + segments.map(encodeURIComponent).join("/");
  let url: URL;
  try {
    url = new URL(client.buildUrl({ url: path }) + search);
  } catch {
    return undefined;
  }
  let base: URL;
  try {
    base = new URL(client.getConfig().baseUrl ?? "");
  } catch {
    return undefined;
  }
  if (url.origin !== base.origin || url.pathname !== path || !url.pathname.startsWith(API_V1)) return undefined;
  return url;
}

/** The target and decoded segments of a `/bff/<target>/<path>` request, from its raw path. */
function route(request: NextRequest): { target: ForwardTarget; segments: string[] } | undefined {
  const { pathname } = new URL(request.url);
  if (!pathname.startsWith(PREFIX)) return undefined;
  const [target, ...raw] = pathname.slice(PREFIX.length).split("/");
  if (!TARGETS.has(target)) return undefined;
  try {
    return { target: target as ForwardTarget, segments: raw.map((segment) => decodeURIComponent(segment)) };
  } catch {
    return undefined;
  }
}

export function sessionTokens(session: Session): string[] {
  const { api, identity, refreshToken } = session.data;
  return [api?.value, identity?.value, refreshToken].filter((token): token is string => !!token);
}

export function holdsToken(value: string, tokens: readonly string[]): boolean {
  return tokens.some((token) => value.includes(token));
}

// A JSON string literal, key or value. In text JSON.parse has accepted, every `"` outside a string
// opens one, so scanning from the start finds each literal in turn.
const JSON_STRING = /"(?:[^"\\]|\\.)*"/g;

/**
 * Whether any string literal of the text, key or value, holds a token once JSON's escapes are
 * decoded. The literals are read from the text, not from the parsed value: JSON.parse keeps only the
 * last of duplicate members, while the text sent holds them all.
 */
function jsonTextHoldsToken(text: string, tokens: readonly string[]): boolean {
  for (const [literal] of text.matchAll(JSON_STRING)) {
    if (holdsToken(JSON.parse(literal) as string, tokens)) return true;
  }
  return false;
}

/**
 * The browser's answer, failing closed: the upstream's status, and its body only as JSON that holds
 * no token of the session, neither in its text nor in any string literal, key or value, once JSON's
 * escapes are decoded, duplicate members included. The bytes are passed unchanged, so no number loses its precision. The content type is the
 * BFF's own; `Retry-After` is copied only as digits holding no token; no other upstream header,
 * `Set-Cookie` included. The upstreams' `/api/v1` issues no token (the token endpoint is outside the
 * allowlist): this is a defence in depth (ADR-ARCH-064).
 */
export async function relay(upstream: Response, tokens: readonly string[]): Promise<Response> {
  const headers = new Headers({ "cache-control": "no-store" });
  const retryAfter = upstream.headers.get("retry-after");
  if (retryAfter !== null && /^\d{1,10}$/.test(retryAfter) && !holdsToken(retryAfter, tokens)) {
    headers.set("retry-after", retryAfter);
  }
  const bytes = new Uint8Array(await upstream.arrayBuffer());
  if (bytes.length === 0) {
    return new Response(null, { status: upstream.status, headers });
  }
  const mediaType = (upstream.headers.get("content-type") ?? "").split(";")[0].trim().toLowerCase();
  if (!JSON_TYPES.has(mediaType)) return answer(502);
  let text: string;
  try {
    text = new TextDecoder("utf-8", { fatal: true }).decode(bytes);
    JSON.parse(text);
  } catch {
    return answer(502);
  }
  if (holdsToken(text, tokens) || jsonTextHoldsToken(text, tokens)) return answer(502);
  headers.set("content-type", mediaType);
  return new Response(bytes, { status: upstream.status, headers });
}

/** 500 for a setting refused, named in the log; 503 for any other fault. */
export function fault(error: unknown, what: string): Response {
  if (!(error instanceof ServerConfigError)) return answer(503);
  console.error(`${what}: ${error.message}`);
  return answer(500);
}

export async function forward(request: NextRequest, deps: ForwardDependencies): Promise<Response> {
  const refusal = csrfRefusal(request);
  if (refusal) return refusal;

  const parsed = route(request);
  if (!parsed) return answer(404);
  const { target, segments } = parsed;
  if (target === "identity" && refusedIdentityPath(segments)) return answer(404);
  if (target === "api" && refusedApiPost(request.method, segments)) return answer(404);
  const url = destination(target, segments, new URL(request.url).search, deps.clients);
  if (!url) return answer(404);

  let session: Session | undefined;
  try {
    session = deps.readSession(request);
  } catch {
    // The store could not be read (a lock held past its timeout, a file it cannot open): nothing is
    // forwarded, and the answer is the BFF's own.
    return answer(503);
  }
  if (!session) return answer(401);

  // The identity host counts requests by the browser's address (ADR-ARCH-086 decision 1): without it,
  // nothing is asked of that host, a refresh included.
  let address: string | undefined;
  if (target === "identity") {
    try {
      address = deps.browserAddress();
    } catch (error) {
      return fault(error, "Request not forwarded");
    }
    if (address === undefined) return answer(503);
  }

  // Before an operation of the identity host, a token obtained by `scope=identity` (ADR-ARCH-059
  // decision 6). A refused refresh has ended the session: the person signs in again.
  let outcome: RefreshOutcome;
  try {
    outcome = await deps.freshSession(session, target);
  } catch (error) {
    return fault(error, "Session not refreshed");
  }
  if (outcome === "ended") return answer(401);
  if (outcome === "unavailable") return answer(503);
  session = outcome.session;
  const token = session.data[target];
  if (!token) return answer(401);

  const headers = new Headers({ authorization: `Bearer ${token.value}` });
  for (const name of REQUEST_HEADERS) {
    const value = request.headers.get(name);
    if (value !== null) headers.set(name, value);
  }
  const method = request.method.toUpperCase();
  let body: ArrayBuffer | undefined;
  if (method !== "GET" && method !== "HEAD") {
    body = await wholeBody(request);
    if (!body) return answer(413);
  }

  // Last, since the proof is short-lived and the body's arrival takes its own time.
  if (address !== undefined) {
    try {
      headers.set(CLIENT_ADDRESS_HEADER, deps.proveAddress(address, token.value));
    } catch (error) {
      return fault(error, "Request not forwarded");
    }
  }

  let upstream: Response;
  try {
    const fetchImpl = deps.clients[target].getConfig().fetch ?? globalThis.fetch;
    upstream = await fetchImpl(url.href, { method, headers, body, redirect: "error" });
  } catch {
    return answer(502);
  }
  try {
    return await relay(upstream, sessionTokens(session));
  } catch {
    return answer(502);
  }
}
