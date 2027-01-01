import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

import { afterEach, beforeEach, expect, it, vi } from "vitest";

import { shownCompanies } from "../../src/lib/founding-page";
import { readCompanyAccess, readCompanyIds, readWorkspaces, readWorkspacesForPage, type Workspace } from "../../src/server/data/found-company";
import { closeSessionStore, type SessionData, sessionStore } from "../../src/server/session";
import { companyOf, workspaceOf } from "../support/fake-identifiers.mjs";
import { API, IDENTITY, KEYS, WEB } from "../support/sign-in";

const cookie = vi.hoisted(() => ({ value: undefined as string | undefined, read: null as string | null }));
vi.mock("next/headers", () => ({
  cookies: async () => ({ get: (name: string) => (name === "__Host-Http-session" && cookie.value ? { name, value: cookie.value } : undefined) }),
  headers: async () => ({ get: (name: string) => (name === "x-page-read" ? cookie.read : null) }),
}));
vi.mock("next/server", () => ({ connection: async () => {} }));

const TOKEN = "api-token-of-the-session";
/** The identifiers of two companies, and of the workspaces. */
const [O1, O2] = [companyOf("o", 1), companyOf("o", 2)];
const [W1, W2, W3] = [1, 2, 3].map((index) => workspaceOf("w", index));
const NORD = { id: W1, name: "Chantier Nord", organizationId: O1 };
const SUD = { id: W2, name: "Chantier Sud", organizationId: O1 };
const AUTRE = { id: W3, name: "Kouadio BTP", organizationId: O2 };
const company = (id: string, name: string) => ({ id, name, status: "declared" });

type Answers = Record<string, (request: Request) => Response | Promise<Response>>;
let requests: Request[];
let log: ReturnType<typeof vi.spyOn>;
let dir: string;

/** What the API and the identity host answer, by path; anything else is a 404. */
function answering(answers: Answers) {
  vi.stubGlobal("fetch", async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = new Request(input, init);
    requests.push(request);
    return (answers[new URL(request.url).pathname] ?? (() => new Response(null, { status: 404 })))(request);
  });
}

function signedIn(data: SessionData = {}) {
  cookie.value = sessionStore().create({ api: { value: TOKEN, expiresAt: Date.now() + 600_000 }, refreshToken: "refresh-token-1", ...data }).id;
}
const expiring = { api: { value: TOKEN, expiresAt: Date.now() - 1 } };
const granted = () => Response.json({ access_token: "renewed-token", token_type: "Bearer", expires_in: 600, refresh_token: "refresh-token-2" });

beforeEach(() => {
  requests = [];
  cookie.value = undefined;
  dir = mkdtempSync(join(tmpdir(), "bff-company-"));
  vi.stubEnv("API_BASE_URL", API);
  vi.stubEnv("IDENTITY_BASE_URL", IDENTITY);
  vi.stubEnv("WEB_BASE_URL", WEB);
  vi.stubEnv("IDENTITY_CLIENT_PRIVATE_KEY", KEYS.privatePem);
  vi.stubEnv("SESSION_DATABASE_PATH", join(dir, "sessions.db"));
  log = vi.spyOn(console, "error").mockImplementation(() => {});
});
afterEach(() => {
  const logged = JSON.stringify(log.mock.calls);
  for (const text of [TOKEN, "renewed-token", "refresh-token", NORD.name, "Entreprise de test"]) expect(logged).not.toContain(text);
  closeSessionStore();
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  rmSync(dir, { recursive: true, force: true });
});

it("gives each workspace with its company, by identifiers and names only, with the person's own token", async () => {
  signedIn();
  answering({
    "/api/v1/workspaces": () => Response.json([NORD, SUD, AUTRE]),
    [`/api/v1/organizations/${O1}`]: () => Response.json(company(O1, "Entreprise de test")),
    [`/api/v1/organizations/${O2}`]: () => Response.json(company(O2, "Kouadio BTP")),
  });
  expect(await readWorkspaces()).toEqual([
    { ...NORD, company: "Entreprise de test" },
    { ...SUD, company: "Entreprise de test" },
    { ...AUTRE, company: "Kouadio BTP" },
  ]);
  // One read for each company, whatever its number of workspaces.
  expect(requests.map((r) => r.url).sort()).toEqual([`${API}/api/v1/organizations/${O1}`, `${API}/api/v1/organizations/${O2}`, `${API}/api/v1/workspaces`].sort());
  for (const request of requests) {
    expect(request.headers.get("authorization")).toBe(`Bearer ${TOKEN}`);
    expect([request.redirect, request.cache]).toEqual(["error", "no-store"]);
  }
});

it("reads again on every call", async () => {
  signedIn();
  answering({ "/api/v1/workspaces": () => Response.json([]) });
  expect(await readWorkspaces()).toEqual([]);
  expect(await readWorkspaces()).toEqual([]);
  expect(requests).toHaveLength(2);
});

it.each<[string, () => Response | Promise<Response>]>([
  ["404, the person not being a member", () => new Response(null, { status: 404 })],
  ["500", () => new Response(null, { status: 500 })],
  ["no answer", () => Promise.reject(new TypeError("fetch failed"))],
  ["another body", () => Response.json({ hello: "world" })],
  ["a name that holds a token", () => Response.json(company(O1, `x ${TOKEN} x`))],
])("leaves the company out when its read gives %s", async (_name, organization) => {
  signedIn();
  answering({ "/api/v1/workspaces": () => Response.json([NORD]), [`/api/v1/organizations/${O1}`]: organization });
  expect(await readWorkspaces()).toEqual([NORD]);
});

it.each<[string, () => Response | Promise<Response>]>([
  ["an error", () => new Response(null, { status: 503 })],
  ["no answer", () => Promise.reject(new TypeError("fetch failed"))],
  ["a proxy's page", () => new Response("<html>maintenance</html>", { headers: { "content-type": "text/html" } })],
  ["a proxy's page said to be JSON", () => new Response("<html>", { headers: { "content-type": "application/json" } })],
  ["an empty body", () => new Response(null, { status: 200 })],
  ["no content", () => new Response(null, { status: 204 })],
  ["an object", () => Response.json({ contacts: [] })],
  ["a workspace without a name", () => Response.json([NORD, { id: W2, organizationId: O1 }])],
  ["a workspace whose identifier is not canonical", () => Response.json([{ ...NORD, id: W1.toUpperCase() }])],
  ["a company whose identifier is an address", () => Response.json([{ ...NORD, organizationId: "../../sign-in" }])],
  ["a name that holds the access token", () => Response.json([{ ...NORD, name: TOKEN }])],
  ["a name that holds the refresh token", () => Response.json([{ ...NORD, name: "refresh-token-1" }])],
])("never takes %s for a person with no company", async (_name, workspaces) => {
  signedIn();
  answering({ "/api/v1/workspaces": workspaces });
  expect(await readWorkspaces()).toBe("unreadable");
  expect(log).toHaveBeenCalled();
});

it("gives up on an API that does not answer in time", async () => {
  signedIn();
  answering({
    "/api/v1/workspaces": (request) => new Promise((_resolve, reject) => request.signal.addEventListener("abort", () => reject(request.signal.reason))),
  });
  expect(await readWorkspaces(50)).toBe("unreadable");
});

it("reads every company, a few at a time", async () => {
  signedIn();
  const many = Array.from({ length: 60 }, (_, n) => ({ id: workspaceOf("many", n), name: `Chantier ${n}`, organizationId: companyOf("many", n) }));
  let running = 0;
  let most = 0;
  answering({
    "/api/v1/workspaces": () => Response.json(many),
    ...Object.fromEntries(
      many.map(({ organizationId: id }) => [
        `/api/v1/organizations/${id}`,
        async () => {
          most = Math.max(most, ++running);
          await new Promise((resolve) => setTimeout(resolve, 2));
          running -= 1;
          return Response.json(company(id, `Entreprise ${id}`));
        },
      ]),
    ),
  });
  const workspaces = await readWorkspaces();
  expect(most).toBe(5);
  expect(requests).toHaveLength(1 + 60);
  expect(workspaces).toEqual(many.map((one) => ({ ...one, company: `Entreprise ${one.organizationId}` })));
});

it("asks for no other company once the time is over", async () => {
  signedIn();
  const many = Array.from({ length: 60 }, (_, n) => ({ id: workspaceOf("many", n), name: `Chantier ${n}`, organizationId: companyOf("many", n) }));
  const late = (request: Request) => new Promise<Response>((_resolve, reject) => request.signal.addEventListener("abort", () => reject(request.signal.reason)));
  answering({
    "/api/v1/workspaces": () => Response.json(many),
    ...Object.fromEntries(many.map(({ organizationId: id }) => [`/api/v1/organizations/${id}`, late])),
  });
  expect(await readWorkspaces(50)).toEqual(many);
  expect(requests).toHaveLength(1 + 5);
  expect(log).toHaveBeenCalledWith("Organization not read: no answer in time");
});

it("says the session is over when it ends between the workspaces and a company", async () => {
  signedIn();
  answering({
    "/api/v1/workspaces": () => Response.json([NORD, { id: W2, name: "Chantier Sud", organizationId: O2 }]),
    [`/api/v1/organizations/${O1}`]: () => Response.json(company(O1, "Entreprise de test")),
    [`/api/v1/organizations/${O2}`]: () => new Response(null, { status: 401 }),
  });
  expect(await readWorkspaces()).toBe("ended");
});

it("says the session is over without one, or when the API refuses its token", async () => {
  answering({ "/api/v1/workspaces": () => new Response(null, { status: 401 }) });
  expect(await readWorkspaces()).toBe("ended");
  cookie.value = "A".repeat(43);
  expect(await readWorkspaces()).toBe("ended");
  expect(requests).toEqual([]);
  signedIn();
  expect(await readWorkspaces()).toBe("ended");
  expect(requests).toHaveLength(1);
});

it("refreshes an expired token first, however long it takes, and keeps the new ones", async () => {
  signedIn(expiring);
  answering({
    "/connect/token": () => new Promise((resolve) => setTimeout(() => resolve(granted()), 150)),
    "/api/v1/workspaces": () => Response.json([]),
  });
  // Above the limit given to the API's reads.
  expect(await readWorkspaces(100)).toEqual([]);
  expect(requests.at(-1)?.headers.get("authorization")).toBe("Bearer renewed-token");
  expect(sessionStore().read(cookie.value!)?.data.refreshToken).toBe("refresh-token-2");
});

it("tells a refused refresh, which ends the session, from one that failed", async () => {
  signedIn(expiring);
  answering({ "/connect/token": () => Response.json({ error: "server_error" }, { status: 500 }) });
  expect(await readWorkspaces()).toBe("unreadable");
  answering({ "/connect/token": () => Response.json({ error: "invalid_grant" }, { status: 400 }) });
  expect(await readWorkspaces()).toBe("ended");
  expect(sessionStore().read(cookie.value!)).toBeUndefined();
  expect(requests.every((r) => r.url.endsWith("/connect/token"))).toBe(true);
});

it("is unreadable when the session store cannot be read", async () => {
  cookie.value = "A".repeat(43);
  vi.stubEnv("SESSION_DATABASE_PATH", dir);
  answering({});
  expect(await readWorkspaces()).toBe("unreadable");
});

it("the names come with the number of the read that asked for them, which changes nothing of what is read", async () => {
  signedIn();
  answering({ "/api/v1/workspaces": () => Response.json([NORD]), [`/api/v1/organizations/${O1}`]: () => Response.json(company(O1, "Entreprise de test")) });
  const workspaces = [{ ...NORD, company: "Entreprise de test" }];
  for (const [header, number] of [["7", 7], [null, 0], ["7; drop", 0]] as const) {
    cookie.read = header;
    expect(await readWorkspacesForPage()).toEqual({ workspaces, number });
  }
  cookie.value = undefined;
  cookie.read = "8";
  expect(await readWorkspacesForPage()).toEqual({ workspaces: "ended", number: 8 });
  cookie.read = null;
});

it("counts as shown the companies whose name was read, once each, and not one listed without it", async () => {
  signedIn();
  answering({
    "/api/v1/workspaces": () => Response.json([NORD, AUTRE]),
    [`/api/v1/organizations/${O1}`]: () => Response.json({ id: O1, name: "Entreprise de test" }),
    [`/api/v1/organizations/${O2}`]: () => new Response(null, { status: 503 }),
  });
  const { workspaces } = await readWorkspacesForPage();
  expect(workspaces).toEqual([{ ...NORD, company: "Entreprise de test" }, AUTRE]);
  expect(shownCompanies([...(workspaces as Workspace[]), { ...SUD, company: "Entreprise de test" }])).toEqual([O1]);
});

it("gives the companies of the person once each, and none when they were not read", async () => {
  signedIn();
  answering({ "/api/v1/workspaces": () => Response.json([NORD, SUD, AUTRE]) });
  expect(await readCompanyIds()).toEqual([O1, O2]);
  answering({ "/api/v1/workspaces": () => Response.json([]) });
  expect(await readCompanyIds()).toEqual([]);
  answering({ "/api/v1/workspaces": () => new Response(null, { status: 503 }) });
  expect(await readCompanyIds()).toBeUndefined();
  cookie.value = undefined;
  expect(await readCompanyIds()).toBeUndefined();
});

/** What was asked of one company itself, its name's read for the workspaces left out. */
const asked = (id: string) => requests.filter(({ url }) => url.endsWith(`/organizations/${encodeURIComponent(id)}`)).length;
const OWNED = companyOf("owned");

it("knows a company by the workspaces the person enters, and gives those of that company only", async () => {
  signedIn();
  answering({ "/api/v1/workspaces": () => Response.json([NORD, SUD, AUTRE]) });
  for (const settings of [false, true]) {
    expect(await readCompanyAccess(O1, { settings })).toEqual({ workspaces: [W1, W2] });
    expect(await readCompanyAccess(O2, { settings })).toEqual({ workspaces: [W3] });
  }
});

it.each([
  ["another person's, or none at all", OWNED],
  ["in upper case", O1.toUpperCase()],
  ["malformed", "x"],
  ["a path", "../workspaces"],
  ["encoded", "%2e%2e"],
])("hides a company that is not theirs, the same for each cause: %s", async (_name, id) => {
  signedIn();
  answering({ "/api/v1/workspaces": () => Response.json([NORD]) });
  expect(await readCompanyAccess(id)).toEqual({ hidden: true, alone: false });
  expect(asked(id)).toBe(0);
  expect(await readCompanyAccess(id, { settings: true })).toEqual({ hidden: true, alone: false });
  // Nothing of an address that is no identifier is sent.
  expect(asked(id)).toBe(id === OWNED ? 1 : 0);
  expect(requests.every(({ url }) => /\/(workspaces|organizations\/[0-9a-f-]{36})$/.test(url))).toBe(true);
  answering({ "/api/v1/workspaces": () => Response.json([]) });
  expect(await readCompanyAccess(id)).toEqual({ hidden: true, alone: true });
});

it("knows a company owned without a workspace, for « Réglages » only, with the person's own token", async () => {
  signedIn();
  answering({ "/api/v1/workspaces": () => Response.json([NORD]), [`/api/v1/organizations/${OWNED}`]: () => Response.json(company(OWNED, "Kouadio BTP")) });
  expect(await readCompanyAccess(OWNED)).toEqual({ hidden: true, alone: false });
  expect(await readCompanyAccess(OWNED, { settings: true })).toEqual({ workspaces: [] });
  const request = requests.at(-1)!;
  expect([request.headers.get("authorization"), request.redirect, request.cache]).toEqual([`Bearer ${TOKEN}`, "error", "no-store"]);
});

it.each<[string, string, () => Response | Promise<Response>]>([
  ["ended", "401", () => new Response(null, { status: 401 })],
  ["unreadable", "500", () => new Response(null, { status: 500 })],
  ["unreadable", "no answer", () => Promise.reject(new TypeError("fetch failed"))],
  ["unreadable", "another company", () => Response.json(company(O2, "Kouadio BTP"))],
  ["unreadable", "a proxy's page", () => new Response("<html>", { headers: { "content-type": "text/html" } })],
])("never takes a read that failed for a company that is hidden: %s on %s", async (outcome, _name, organization) => {
  signedIn();
  answering({ "/api/v1/workspaces": () => Response.json([NORD]), [`/api/v1/organizations/${OWNED}`]: organization });
  expect(await readCompanyAccess(OWNED, { settings: true })).toBe(outcome);
});

it("says what the workspaces' read says when it gives none", async () => {
  expect(await readCompanyAccess(O1)).toBe("ended");
  signedIn();
  answering({ "/api/v1/workspaces": () => new Response(null, { status: 503 }) });
  expect(await readCompanyAccess(O1, { settings: true })).toBe("unreadable");
  expect(asked(O1)).toBe(0);
});
