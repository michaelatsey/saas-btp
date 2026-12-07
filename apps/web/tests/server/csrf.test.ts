import { NextRequest } from "next/server";
import { describe, expect, it } from "vitest";

import { proxy } from "../../src/proxy";
import { CSRF_HEADER, csrfRefusal } from "../../src/server/bff/csrf";

// CSRF (ADR-ARCH-059 decision 6, RFC 10017 §6.1.3.3.2): every state-changing request carries the
// custom header the BFF requires. The proxy holds it for every route; each state-changing Route
// Handler holds it again (tests/server/forward.test.ts), since Next.js's guide says not to rely on
// the proxy alone.

const url = "https://web.example.test/bff/api/workspaces";
const STATE_CHANGING = ["POST", "PUT", "PATCH", "DELETE"];
const SAFE = ["GET", "HEAD", "OPTIONS"];

function request(method: string, headers: Record<string, string> = {}) {
  return new NextRequest(url, { method, headers });
}

describe("the CSRF header", () => {
  it("is X-CSRF: 1", () => {
    expect(CSRF_HEADER).toBe("x-csrf");
  });

  it.each(STATE_CHANGING)("refuses a %s without it, 403 with no body", async (method) => {
    const refusal = csrfRefusal(request(method));
    expect(refusal?.status).toBe(403);
    expect(await refusal?.text()).toBe("");
  });

  it.each(STATE_CHANGING.flatMap((method) => ["0", "true", "", "01", "11"].map((value) => [method, value])))(
    "refuses a %s whose header is %j rather than 1",
    (method, value) => {
      expect(csrfRefusal(request(method, { "X-CSRF": value }))?.status).toBe(403);
    },
  );

  it.each(STATE_CHANGING)("lets a %s that carries it through", (method) => {
    expect(csrfRefusal(request(method, { "X-CSRF": "1" }))).toBeUndefined();
  });

  it.each(SAFE)("does not require it on a %s, which changes nothing", (method) => {
    expect(csrfRefusal(request(method))).toBeUndefined();
  });
});

describe("the proxy", () => {
  it.each(STATE_CHANGING.flatMap((method) => ["/", "/bff/api/workspaces", "/bff/identity/me/means", "/any/page"].map((path) => [method, path])))(
    "refuses a %s to %s without the header, before any route runs",
    (method, path) => {
      const response = proxy(new NextRequest(`https://web.example.test${path}`, { method }));
      expect(response.status).toBe(403);
      expect(response.headers.get("x-middleware-next")).toBeNull();
    },
  );

  it.each(STATE_CHANGING)("passes a %s that carries the header on to its route", (method) => {
    const response = proxy(new NextRequest(url, { method, headers: { "X-CSRF": "1" } }));
    expect(response.headers.get("x-middleware-next")).toBe("1");
  });

  it.each(SAFE)("passes a %s without the header on to its route", (method) => {
    expect(proxy(new NextRequest(url, { method })).headers.get("x-middleware-next")).toBe("1");
  });
});
