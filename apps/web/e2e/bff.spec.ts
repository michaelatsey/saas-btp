import { expect, test } from "@playwright/test";

// The BFF in the built application (`next start`): the proxy refuses a state-changing request without
// `X-CSRF: 1`, and the forwarding Route Handler opens the session store, a SQLite file through
// `node:sqlite`, on `SESSION_DATABASE_PATH` (playwright.config.ts). The rules themselves are tested
// in tests/server/ (Vitest); this shows they hold in the build. A well-formed identifier that names
// no session makes the handler read the store, and answer 401 without forwarding anything.
const UNKNOWN_SESSION = `__Host-Http-session=${"A".repeat(43)}`;

test("the built server refuses a state-changing request without the CSRF header", async ({ request }) => {
  const response = await request.post("/bff/api/organizations", { data: {} });
  expect(response.status()).toBe(403);
  expect(await response.text()).toBe("");
});

test("the built server opens the session store and forwards nothing without a session", async ({ request }) => {
  const cases: Record<string, string>[] = [{}, { cookie: UNKNOWN_SESSION }];
  for (const headers of cases) {
    const response = await request.get("/bff/api/ping", { headers });
    expect(response.status(), JSON.stringify(headers)).toBe(401);
    expect(response.headers()["cache-control"]).toBe("no-store");
  }
  const withHeader = await request.post("/bff/api/organizations", { data: {}, headers: { cookie: UNKNOWN_SESSION, "X-CSRF": "1" } });
  expect(withHeader.status()).toBe(401);
});

test("the built server refuses a destination outside the allowlist", async ({ request }) => {
  for (const path of ["/bff/other/ping", "/bff/identity/sign-in/codes", "/bff/api/a%2Fb"]) {
    expect((await request.get(path, { headers: { cookie: UNKNOWN_SESSION } })).status(), path).toBe(404);
  }
});
