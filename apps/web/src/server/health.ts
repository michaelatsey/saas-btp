import "server-only";

import { sessionStore } from "./session";

/**
 * Whether this server can serve: its session store opens, can be read and is not read-only
 * (ADR-ARCH-068).
 * A setting missing at start never gets here: every request is then a 500 (src/instrumentation.ts).
 * Not the API nor the identity host: their failure must not take the web application out of service.
 * The answer is the status alone; the cause goes to the server's log.
 */
export function readiness(): Response {
  let status = 200;
  try {
    sessionStore().check();
  } catch (error) {
    console.error(`Not ready: ${error instanceof Error ? error.message : String(error)}`);
    status = 503;
  }
  return new Response(null, { status, headers: { "cache-control": "no-store" } });
}
