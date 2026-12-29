import "server-only";

import { AsyncLocalStorage } from "node:async_hooks";
import { subscribe } from "node:diagnostics_channel";
import type { IncomingMessage } from "node:http";

import { readKnownProxy } from "./config";
import { normalizeIpAddress } from "./ip-address";

// The address of the browser a request comes from (ADR-ARCH-086 decision 1). Next.js gives a Route
// Handler no socket, and rewrites X-Forwarded-For: both are kept here as Node.js's HTTP server received
// them, before Next.js runs, for the time of the request. Nothing here logs an address.

type Connection = { peer: string | undefined; forwardedFor: string | undefined; arrivedAt: number };
type Capture = { connections: AsyncLocalStorage<Connection>; subscribed: boolean };

// Next.js bundles src/instrumentation.ts, which subscribes, apart from the Route Handlers, which read:
// each bundle may hold a copy of this module, so what they share is on the process's global object.
const KEY = Symbol.for("saas-btp.web.connections");
const shared = globalThis as { [KEY]?: Capture };
const capture = (shared[KEY] ??= { connections: new AsyncLocalStorage(), subscribed: false });

/** The value of the last X-Forwarded-For line, as received; undefined without one. */
function lastForwardedFor(rawHeaders: readonly string[]): string | undefined {
  for (let index = rawHeaders.length - 2; index >= 0; index -= 2) {
    if (rawHeaders[index].toLowerCase() === "x-forwarded-for") return rawHeaders[index + 1];
  }
  return undefined;
}

/** From this time since its arrival, `POST /bff/founding` is over (ADR-ARCH-090 point 6): the page waits 35 s. */
export const FOUNDING_END_MS = 31_000;

/**
 * Closes the connection of a founding whose body is not whole at `FOUNDING_END_MS`: the page reads it as no
 * answer. Only here can it be done: src/proxy.ts runs before every route, and Next.js then waits for the whole
 * body before the Route Handler starts.
 */
function endUnfinishedFounding(request: IncomingMessage): void {
  if (request.method !== "POST" || request.url?.split("?")[0] !== "/bff/founding") return;
  const timer = setTimeout(() => {
    if (!request.complete) request.destroy();
  }, FOUNDING_END_MS);
  // A server that stops does not wait for it.
  timer.unref();
  // Emitted once the body was read to its end, or the connection closed.
  request.once("close", () => clearTimeout(timer));
}

/** Keeps each request's connection from now on. Called once by the server, before it serves a request. */
export function captureConnections(): void {
  if (capture.subscribed) return;
  capture.subscribed = true;
  subscribe("http.server.request.start", (message) => {
    const { request } = message as { request: IncomingMessage };
    // The channel is published synchronously, just before the server runs the request: what it enters
    // here is that request's own, on a reused connection too, whose next request enters its own.
    capture.connections.enterWith({ peer: request.socket.remoteAddress, forwardedFor: lastForwardedFor(request.rawHeaders), arrivedAt: performance.now() });
    endUnfinishedFounding(request);
  });
}

/**
 * When Node.js received the request, on the process's monotonic clock (`performance.now`): before the proxy
 * ran and the body was buffered, which a Route Handler does not see. Undefined when it is not known.
 */
export function requestArrivedAt(): number | undefined {
  return capture.connections.getStore()?.arrivedAt;
}

/**
 * The browser's address, normalised, or undefined when it is not known: the text after the last comma of
 * the last X-Forwarded-For line, which the edge writes, from the known proxy only. What comes before it is
 * the visitor's own writing, never used. Throws a `ServerConfigError` when `WEB_KNOWN_PROXY` is missing or
 * invalid; `next dev` alone does without it, and then takes the socket's peer.
 */
export function browserAddress(): string | undefined {
  const connection = capture.connections.getStore();
  const peer = normalizeIpAddress(connection?.peer ?? "");
  if (process.env.NODE_ENV === "development" && !process.env.WEB_KNOWN_PROXY) return peer;
  if (readKnownProxy() !== peer || connection?.forwardedFor === undefined) return undefined;
  const { forwardedFor } = connection;
  return normalizeIpAddress(forwardedFor.slice(forwardedFor.lastIndexOf(",") + 1).trim());
}
