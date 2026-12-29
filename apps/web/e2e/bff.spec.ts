import { type ChildProcess, spawn } from "node:child_process";
import { once } from "node:events";
import { createRequire } from "node:module";

import { type APIRequestContext, expect } from "@playwright/test";

import { state } from "./checks";
import { test } from "./test";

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
  const withHeader = await request.post("/bff/api/workspaces", { data: {}, headers: { cookie: UNKNOWN_SESSION, "X-CSRF": "1" } });
  expect(withHeader.status()).toBe(401);
});

test("the built server refuses a destination outside the allowlist", async ({ request }) => {
  for (const path of ["/bff/other/ping", "/bff/identity/sign-in/codes", "/bff/api/a%2Fb"]) {
    expect((await request.get(path, { headers: { cookie: UNKNOWN_SESSION } })).status(), path).toBe(404);
  }
});

// The founding (BP-001 contract.md §6, ADR-ARCH-090): tests/server/founding.test.ts holds its rules, and what
// follows shows them in the build.
const STUB = "http://127.0.0.1:4010";
const SESSION = "__Host-Http-session";
const REFERENCE = "01890a5d-ac96-774b-bcce-b302099a8057";
const NAMES = { organizationName: "Entreprise de test", workspaceName: "Entreprise de test" };

const setStub = async (request: APIRequestContext, data: object) => expect((await request.post(`${STUB}/__stub/state`, { data })).status()).toBe(204);
const foundings = async (request: APIRequestContext) => (await (await request.get(`${STUB}/__stub/foundings`)).json()) as Record<string, unknown>[];

/**
 * A second server on the same session file, as a rolling update starts one, whose output the test reads:
 * Playwright keeps the first one's to itself. The settings are playwright.config.ts's.
 */
async function secondServer(port: number): Promise<{ url: string; output: () => string; stop: () => Promise<void> }> {
  const next = createRequire(import.meta.url).resolve("next/dist/bin/next");
  const child: ChildProcess = spawn(process.execPath, [next, "start", "-p", String(port), "-H", "127.0.0.1"], {
    env: {
      ...process.env,
      API_BASE_URL: STUB,
      IDENTITY_BASE_URL: "http://localhost:4010",
      SESSION_DATABASE_PATH: process.env.E2E_SESSION_DATABASE_PATH,
      WEB_BASE_URL: "http://127.0.0.1:3100",
      IDENTITY_CLIENT_PRIVATE_KEY: process.env.E2E_CLIENT_PRIVATE_KEY,
      WEB_KNOWN_PROXY: "127.0.0.1",
    },
  });
  let output = "";
  for (const stream of [child.stdout!, child.stderr!]) stream.on("data", (chunk) => (output += chunk));
  const url = `http://127.0.0.1:${port}`;
  const stop = async () => {
    if (child.exitCode !== null || child.signalCode !== null) return;
    const exited = once(child, "exit");
    child.kill();
    await exited;
  };
  try {
    await expect.poll(async () => (await fetch(`${url}/health/ready`).catch(() => undefined))?.status, { timeout: 20_000 }).toBe(200);
  } catch (error) {
    await stop();
    throw error;
  }
  return { url, output: () => output, stop };
}

test("BP001_AC_18_the_built_server_forwards_no_operation_of_a_founding_whatever_the_letter_case", async ({ request }) => {
  const before = (await foundings(request)).length;
  for (const path of ["organizations", "Organizations", "founding-references", "FOUNDING-REFERENCES"]) {
    const response = await request.post(`/bff/api/${path}`, { data: {}, headers: { cookie: UNKNOWN_SESSION, "X-CSRF": "1" } });
    expect(response.status(), path).toBe(404);
  }
  expect(await foundings(request)).toHaveLength(before);
});

test("BP001_AC_10_a_founding_reaches_the_API_once_and_no_token_nor_account_is_in_an_answer_or_a_log", async ({ page, context, request }) => {
  await setStub(request, { person: "none" });
  await page.goto("/");
  await page.getByRole("button", { name: "Se connecter" }).click();
  await expect(state(page, "signed-in")).toBeVisible();
  const cookie = `${SESSION}=${(await context.cookies()).find(({ name }) => name === SESSION)!.value}`;
  const secretsNow = async () => (await (await request.get(`${STUB}/__stub/secrets`)).json()) as { issued: string[]; accounts: string[] };
  const signedInWith = (await secretsNow()).issued.length;
  const before = (await foundings(request)).length;

  const server = await secondServer(3101);
  try {
    const answers: string[] = [];
    const told = async (response: Awaited<ReturnType<typeof request.get>>) => {
      answers.push(JSON.stringify(response.headers()), await response.text());
      return response;
    };
    const post = async (author: string) =>
      told(await request.post(`${server.url}/bff/founding`, { data: { author, organizationId: REFERENCE, ...NAMES }, headers: { cookie, "X-CSRF": "1" } }));

    const asked = await told(await request.get(`${server.url}/bff/founding/author`, { headers: { cookie } }));
    expect(asked.status()).toBe(200);
    const { author } = (await asked.json()) as { author: string };
    expect(author).toMatch(/^[A-Za-z0-9_-]{43}$/);

    // Another author: refused by an answer of its own, nothing sent.
    expect((await post("A".repeat(43))).status()).toBe(412);
    expect(await foundings(request)).toHaveLength(before);

    const founded = await post(author);
    expect(founded.status()).toBe(201);
    expect(await founded.json()).toEqual({ id: REFERENCE, name: NAMES.organizationName, status: "declared" });
    const received = (await foundings(request)).slice(before);
    expect(received).toEqual([{ organizationId: REFERENCE, ...NAMES, replacementId: expect.stringMatching(/^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/) }]);

    await setStub(request, { person: "none", foundingRefused: true });
    expect((await post(author)).status()).toBe(503);
    await expect.poll(server.output).toContain("Founding: the API refused a token refreshed for it (401).");

    const { issued, accounts } = await secretsNow();
    // Each of the two foundings refreshed the session: an access token and a refresh token.
    expect(issued.length).toBe(signedInWith + 4);
    expect(accounts.length).toBeGreaterThan(0);
    const said = [...answers, server.output()].join("\n");
    for (const secret of [...issued, ...accounts]) expect(said.includes(secret)).toBe(false);
  } finally {
    await server.stop();
    await setStub(request, {});
  }
});

test("BP001_AC_18_nobody_signed_in_has_no_author_and_founds_nothing", async ({ request }) => {
  expect((await request.get("/bff/founding/author")).status()).toBe(401);
  const response = await request.post("/bff/founding", { data: { author: "a", organizationId: REFERENCE, ...NAMES }, headers: { "X-CSRF": "1" } });
  expect(response.status()).toBe(401);
});
