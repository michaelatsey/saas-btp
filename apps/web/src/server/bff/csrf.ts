// CSRF (ADR-ARCH-059 decision 6, RFC 10017 §6.1.3.3.2): every state-changing request carries the
// custom header `X-CSRF: 1`. A cross-site page cannot add a custom header without a CORS preflight,
// which the web application's server never grants. Required by the proxy on every route
// (src/proxy.ts) and again by each state-changing Route Handler.
//
// No `server-only` here: the proxy imports this module, and is not bundled under the condition
// that `server-only` requires.
export const CSRF_HEADER = "x-csrf";
export const CSRF_VALUE = "1";

const SAFE_METHODS = new Set(["GET", "HEAD", "OPTIONS"]);

/** A 403 for a state-changing request without the header; undefined when the request may go on. */
export function csrfRefusal(request: Request): Response | undefined {
  if (SAFE_METHODS.has(request.method.toUpperCase())) return undefined;
  if (request.headers.get(CSRF_HEADER) === CSRF_VALUE) return undefined;
  return new Response(null, { status: 403, headers: { "cache-control": "no-store" } });
}
