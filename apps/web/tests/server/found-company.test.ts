import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

import { afterEach, beforeEach, expect, it, vi } from "vitest";

import { readWorkspaces, readWorkspacesForPage } from "../../src/server/data/found-company";
import { closeSessionStore, type SessionData, sessionStore } from "../../src/server/session";
import { API, IDENTITY, KEYS, WEB } from "../support/sign-in";

const cookie = vi.hoisted(() => ({ value: undefined as string | undefined, read: null as string | null }));
vi.mock("next/headers", () => ({
  cookies: async () => ({ get: (name: string) => (name === "__Host-Http-session" && cookie.value ? { name, value: cookie.value } : undefined) }),
  headers: async () => ({ get: (name: string) => (name === "x-page-read" ? cookie.read : null) }),
}));
vi.mock("next/server", () => ({ connection: async () => {} }));

const TOKEN = "api-token-of-the-session";
const NORD = { id: "w1", name: "Chantier Nord", organizationId: "o1" };
const SUD = { id: "w2", name: "Chantier Sud", organizationId: "o1" };
const AUTRE = { id: "w3", name: "Kouassi BTP", organizationId: "o2" };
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

it("gives each workspace with its company, by names only, with the person's own token", async () => {
  signedIn();
  answering({
    "/api/v1/workspaces": () => Response.json([NORD, SUD, AUTRE]),
    "/api/v1/organizations/o1": () => Response.json(company("o1", "Entreprise de test")),
    "/api/v1/organizations/o2": () => Response.json(company("o2", "Kouassi BTP")),
  });
  expect(await readWorkspaces()).toEqual([
    { name: "Chantier Nord", company: "Entreprise de test" },
    { name: "Chantier Sud", company: "Entreprise de test" },
    { name: "Kouassi BTP", company: "Kouassi BTP" },
  ]);
  // One read for each company, whatever its number of workspaces.
  expect(requests.map((r) => r.url).sort()).toEqual([`${API}/api/v1/organizations/o1`, `${API}/api/v1/organizations/o2`, `${API}/api/v1/workspaces`]);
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
  ["a name that holds a token", () => Response.json(company("o1", `x ${TOKEN} x`))],
])("leaves the company out when its read gives %s", async (_name, organization) => {
  signedIn();
  answering({ "/api/v1/workspaces": () => Response.json([NORD]), "/api/v1/organizations/o1": organization });
  expect(await readWorkspaces()).toEqual([{ name: "Chantier Nord" }]);
});

it.each<[string, () => Response | Promise<Response>]>([
  ["an error", () => new Response(null, { status: 503 })],
  ["no answer", () => Promise.reject(new TypeError("fetch failed"))],
  ["a proxy's page", () => new Response("<html>maintenance</html>", { headers: { "content-type": "text/html" } })],
  ["a proxy's page said to be JSON", () => new Response("<html>", { headers: { "content-type": "application/json" } })],
  ["an empty body", () => new Response(null, { status: 200 })],
  ["no content", () => new Response(null, { status: 204 })],
  ["an object", () => Response.json({ contacts: [] })],
  ["a workspace without a name", () => Response.json([NORD, { id: "w2", organizationId: "o1" }])],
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
  const many = Array.from({ length: 60 }, (_, n) => ({ id: `w${n}`, name: `Chantier ${n}`, organizationId: `o${n}` }));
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
  expect(workspaces).toEqual(many.map(({ name, organizationId }) => ({ name, company: `Entreprise ${organizationId}` })));
});

it("asks for no other company once the time is over", async () => {
  signedIn();
  const many = Array.from({ length: 60 }, (_, n) => ({ id: `w${n}`, name: `Chantier ${n}`, organizationId: `o${n}` }));
  const late = (request: Request) => new Promise<Response>((_resolve, reject) => request.signal.addEventListener("abort", () => reject(request.signal.reason)));
  answering({
    "/api/v1/workspaces": () => Response.json(many),
    ...Object.fromEntries(many.map(({ organizationId: id }) => [`/api/v1/organizations/${id}`, late])),
  });
  expect(await readWorkspaces(50)).toEqual(many.map(({ name }) => ({ name })));
  expect(requests).toHaveLength(1 + 5);
  expect(log).toHaveBeenCalledWith("Organization not read: no answer in time");
});

it("says the session is over when it ends between the workspaces and a company", async () => {
  signedIn();
  answering({
    "/api/v1/workspaces": () => Response.json([NORD, { id: "w2", name: "Chantier Sud", organizationId: "o2" }]),
    "/api/v1/organizations/o1": () => Response.json(company("o1", "Entreprise de test")),
    "/api/v1/organizations/o2": () => new Response(null, { status: 401 }),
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
  answering({ "/api/v1/workspaces": () => Response.json([NORD]), "/api/v1/organizations/o1": () => Response.json(company("o1", "Entreprise de test")) });
  const workspaces = [{ name: NORD.name, company: "Entreprise de test" }];
  for (const [header, number] of [["7", 7], [null, 0], ["7; drop", 0]] as const) {
    cookie.read = header;
    expect(await readWorkspacesForPage()).toEqual({ workspaces, number });
  }
  cookie.value = undefined;
  cookie.read = "8";
  expect(await readWorkspacesForPage()).toEqual({ workspaces: "ended", number: 8 });
  cookie.read = null;
});
