import { AsyncResource } from "node:async_hooks";
import { channel } from "node:diagnostics_channel";

import { captureConnections } from "../../src/server/browser-address";

/** The reverse proxy's address, `WEB_KNOWN_PROXY` in the tests, and a browser's. */
export const PROXY = "192.0.2.1";
export const BROWSER = "198.51.100.23";

export type Connection = { peer?: string; forwardedFor?: string | string[] };

/**
 * Runs `run` as Node.js's HTTP server runs a request: the channel it publishes on is the one the
 * application listens to, in an async scope of the request's own. By default, from the proxy.
 */
export function fromConnection<T>({ peer = PROXY, forwardedFor = BROWSER }: Connection, run: () => T): T {
  captureConnections();
  const lines = typeof forwardedFor === "string" ? [forwardedFor] : forwardedFor;
  const socket = { remoteAddress: peer };
  const request = { socket, rawHeaders: ["Host", "web.example.test", ...lines.flatMap((line) => ["X-Forwarded-For", line])] };
  return new AsyncResource("test-request").runInAsyncScope(() => {
    channel("http.server.request.start").publish({ request, socket });
    return run();
  });
}
