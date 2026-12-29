import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

import { NextRequest } from "next/server";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { createServerClients } from "../../src/server/clients";
import { destination, forward, type ForwardDependencies } from "../../src/server/bff/forward";
import { ServerConfigError } from "../../src/server/config";
import type { Session } from "../../src/server/session/store";
import { fromConnection, PROXY } from "../support/connection";
import { KEYS } from "../support/sign-in";

// The BFF's forwarding (ADR-ARCH-059 decisions 6, 8 and 14): only to the API's and the identity
// host's `/api/v1`, with the session's token attached by the server, never the browser's cookies,
// and an answer that carries no token back to the browser.

const NOW = 1_700_000_000_000;
const API = "https://api.example.test";
const IDENTITY = "https://id.example.test";
const API_TOKEN = "eyJhbGciOiJFUzI1NiJ9.api-access-token.sig";
const IDENTITY_TOKEN = "eyJhbGciOiJFUzI1NiJ9.identity-access-token.sig";
// Digits only, so that a Retry-After echoing it passes the syntax check and must be caught as a token.
const REFRESH_TOKEN = "987654321";
const ADDRESS = "198.51.100.23";
const PROOF = "x-saasbtp-client-address";

const session: Session = {
  id: "q7Lw1x0nYQ0r8m2c3D4e5F6g7H8i9J0k1L2m3N4o5P6",
  createdAt: NOW - 1000,
  expiresAt: NOW + 1_000_000,
  data: {
    api: { value: API_TOKEN, expiresAt: NOW + 600_000 },
    identity: { value: IDENTITY_TOKEN, expiresAt: NOW + 600_000 },
    refreshToken: REFRESH_TOKEN,
  },
};

type Call = { url: string; init: RequestInit };

function upstream(response: () => Response | Promise<Response>) {
  const calls: Call[] = [];
  const fetchImpl = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    calls.push({ url: String(input), init: init ?? {} });
    return response();
  });
  return { calls, fetchImpl: fetchImpl as unknown as typeof fetch };
}

function json(body: unknown, init: ResponseInit = {}, contentType = "application/json; charset=utf-8") {
  return new Response(typeof body === "string" ? body : JSON.stringify(body), {
    ...init,
    headers: { "content-type": contentType, ...(init.headers as Record<string, string> | undefined) },
  });
}

// `null`: no session found for the request.
function deps(fetchImpl: typeof fetch, current: Session | null = session): ForwardDependencies {
  return {
    clients: createServerClients({ apiBaseUrl: API, identityBaseUrl: IDENTITY }, fetchImpl),
    readSession: () => current ?? undefined,
    freshSession: async (found) => ({ session: found }),
    browserAddress: () => ADDRESS,
    proveAddress: (address, token) => `proof(${address},${token})`,
  };
}

function request(path: string, init: { method?: string; headers?: Record<string, string>; body?: string } = {}) {
  const method = init.method ?? "GET";
  const headers = { ...(method === "GET" || method === "HEAD" ? {} : { "X-CSRF": "1" }), ...init.headers };
  return new NextRequest(`https://web.example.test${path}`, { method, headers, body: init.body });
}

async function expectNothingForwarded(response: Response, calls: Call[], status: number) {
  expect(response.status).toBe(status);
  expect(calls).toHaveLength(0);
  expect(await response.text()).toBe("");
}

describe("a forward", () => {
  it("reaches the API's /api/v1 with the session's API token, the query kept, no redirect followed, no cookie", async () => {
    const { calls, fetchImpl } = upstream(() => json([{ id: "w1" }]));
    const response = await forward(
      request("/bff/api/workspaces?page=2&q=a%20b", { headers: { cookie: "__Host-Http-session=abc; other=1", accept: "application/json" } }),
      deps(fetchImpl),
    );
    expect(response.status).toBe(200);
    expect(await response.json()).toEqual([{ id: "w1" }]);
    expect(calls).toHaveLength(1);
    const [{ url, init }] = calls;
    expect(url).toBe(`${API}/api/v1/workspaces?page=2&q=a%20b`);
    const target = new URL(url);
    expect(target.origin).toBe(API);
    expect(target.pathname.startsWith("/api/v1/")).toBe(true);
    expect(init.method).toBe("GET");
    expect(init.redirect).toBe("error");
    const headers = new Headers(init.headers);
    expect(headers.get("authorization")).toBe(`Bearer ${API_TOKEN}`);
    expect(headers.get("accept")).toBe("application/json");
    expect(headers.get("cookie")).toBeNull();
    expect([...headers.keys()].sort()).toEqual(["accept", "authorization"]);
  });

  it("reaches the identity host's /api/v1 with the session's identity token", async () => {
    const { calls, fetchImpl } = upstream(() => json({ contacts: [] }));
    const response = await forward(request("/bff/identity/me/means"), deps(fetchImpl));
    expect(response.status).toBe(200);
    expect(calls.map((call) => call.url)).toEqual([`${IDENTITY}/api/v1/me/means`]);
    expect(new Headers(calls[0].init.headers).get("authorization")).toBe(`Bearer ${IDENTITY_TOKEN}`);
  });

  it("forwards a state-changing request's body and content type", async () => {
    const { calls, fetchImpl } = upstream(() => json({ id: "o1" }, { status: 201 }));
    const body = JSON.stringify({ name: "Chantier Nord" });
    const response = await forward(
      request("/bff/api/workspaces", { method: "POST", headers: { "content-type": "application/json" }, body }),
      deps(fetchImpl),
    );
    expect(response.status).toBe(201);
    expect(calls[0].init.method).toBe("POST");
    expect(new Headers(calls[0].init.headers).get("content-type")).toBe("application/json");
    expect(new TextDecoder().decode(calls[0].init.body as ArrayBuffer)).toBe(body);
  });
});

// ADR-ARCH-086 decision 1.
describe("the browser's address", () => {
  const code = (headers: Record<string, string> = {}) => request("/bff/identity/me/codes", { method: "POST", headers: { "content-type": "application/json", ...headers }, body: "{}" });

  it("goes with a code request to the identity host, proved for the token sent", async () => {
    const { calls, fetchImpl } = upstream(() => new Response(null, { status: 202 }));
    const response = await forward(code({ [PROOF]: "forged", "x-forwarded-for": "6.6.6.6" }), deps(fetchImpl));
    expect(response.status).toBe(202);
    expect(calls.map((call) => call.url)).toEqual([`${IDENTITY}/api/v1/me/codes`]);
    const headers = new Headers(calls[0].init.headers);
    expect(headers.get(PROOF)).toBe(`proof(${ADDRESS},${IDENTITY_TOKEN})`);
    expect([...headers.keys()].sort()).toEqual(["authorization", "content-type", PROOF]);
  });

  it("is proved for the token of the refresh, once the body is read", async () => {
    const { calls, fetchImpl } = upstream(() => new Response(null, { status: 202 }));
    const refreshed = { ...session, data: { ...session.data, identity: { value: "refreshed", expiresAt: NOW + 600_000 } } };
    const asked = code();
    const proveAddress = vi.fn((address: string, token: string) => {
      expect(asked.bodyUsed).toBe(true);
      return `proof(${address},${token})`;
    });
    await forward(asked, { ...deps(fetchImpl), freshSession: async () => ({ session: refreshed }), proveAddress });
    expect(new Headers(calls[0].init.headers).get(PROOF)).toBe(`proof(${ADDRESS},refreshed)`);
  });

  it("is neither read nor sent for the API", async () => {
    const { calls, fetchImpl } = upstream(() => json({}));
    const never = () => {
      throw new Error("read");
    };
    expect((await forward(request("/bff/api/ping", { headers: { [PROOF]: "forged" } }), { ...deps(fetchImpl), browserAddress: never, proveAddress: never })).status).toBe(200);
    expect(new Headers(calls[0].init.headers).has(PROOF)).toBe(false);
  });

  const refusedSetting = () => {
    throw new ServerConfigError("WEB_KNOWN_PROXY must be set.");
  };
  const fault = () => {
    throw new Error("fault");
  };
  it.each([
    ["is not known", { browserAddress: () => undefined }, 503, false],
    ["needs a setting that is missing", { browserAddress: refusedSetting }, 500, false],
    ["cannot be proved, a setting missing", { proveAddress: refusedSetting }, 500, true],
    ["cannot be proved", { proveAddress: fault }, 503, true],
  ])("when it %s, nothing is forwarded", async (_, changed, status, refreshes) => {
    const log = vi.spyOn(console, "error").mockImplementation(() => {});
    const { calls, fetchImpl } = upstream(() => json({}));
    const freshSession = vi.fn(async (found: Session) => ({ session: found }));
    await expectNothingForwarded(await forward(code(), { ...deps(fetchImpl), freshSession, ...changed }), calls, status);
    expect(freshSession).toHaveBeenCalledTimes(refreshes ? 1 : 0);
    expect(log.mock.calls.flat().join().includes("WEB_KNOWN_PROXY")).toBe(status === 500);
    log.mockRestore();
  });

  it("is not asked for without a session: the answer stays 401", async () => {
    const { calls, fetchImpl } = upstream(() => json({}));
    await expectNothingForwarded(await forward(code(), { ...deps(fetchImpl, null), browserAddress: refusedSetting }), calls, 401);
  });
});

describe("the CSRF header, held again by the handler", () => {
  it.each(["POST", "PUT", "PATCH", "DELETE"])("refuses a %s without it and forwards nothing", async (method) => {
    const { calls, fetchImpl } = upstream(() => json({}));
    const response = await forward(
      new NextRequest("https://web.example.test/bff/api/workspaces", { method, body: method === "DELETE" ? undefined : "{}" }),
      deps(fetchImpl),
    );
    await expectNothingForwarded(response, calls, 403);
  });
});

// Next.js buffers a request's body for the proxy up to 10 MiB and, past it, gives the Route Handler
// the first 10 MiB without an error (its proxyClientMaxBodySize guide): the BFF never forwards a body
// that may have been cut short.
describe("a request body the proxy may have cut short", () => {
  it("is refused 413 when it reaches the proxy's buffer limit, and nothing is forwarded", async () => {
    const { calls, fetchImpl } = upstream(() => json({}));
    const body = "x".repeat(10 * 1024 * 1024);
    await expectNothingForwarded(await forward(request("/bff/api/workspaces", { method: "POST", body }), deps(fetchImpl)), calls, 413);
  });

  it("is refused 413 when it is shorter than its Content-Length, and nothing is forwarded", async () => {
    const { calls, fetchImpl } = upstream(() => json({}));
    const truncated = request("/bff/api/workspaces", { method: "POST", body: "{}" });
    const lying = new NextRequest(truncated, { headers: { ...Object.fromEntries(truncated.headers), "content-length": "20" } });
    expect(lying.headers.get("content-length")).toBe("20");
    await expectNothingForwarded(await forward(lying, deps(fetchImpl)), calls, 413);
  });

  it("is forwarded just under the limit", async () => {
    const { calls, fetchImpl } = upstream(() => json({}, { status: 201 }));
    const body = "x".repeat(10 * 1024 * 1024 - 1);
    const response = await forward(request("/bff/api/workspaces", { method: "POST", body }), deps(fetchImpl));
    expect(response.status).toBe(201);
    expect((calls[0].init.body as ArrayBuffer).byteLength).toBe(body.length);
  });
});

describe("a forward without a usable session", () => {
  it("is answered 503 with no-store when the session cannot be read, and forwards nothing", async () => {
    const { calls, fetchImpl } = upstream(() => json({}));
    const failing: ForwardDependencies = {
      ...deps(fetchImpl),
      readSession: () => {
        throw new Error("database is locked");
      },
    };
    const response = await forward(request("/bff/api/workspaces"), failing);
    expect(response.headers.get("cache-control")).toBe("no-store");
    await expectNothingForwarded(response, calls, 503);
  });

  it("is refused 401 when no session is found, and forwards nothing", async () => {
    const { calls, fetchImpl } = upstream(() => json({}));
    await expectNothingForwarded(await forward(request("/bff/api/workspaces"), deps(fetchImpl, null)), calls, 401);
  });

  // The refresh itself is refresh.test.ts's: here, what the forward does with its outcome.
  it.each([
    ["ended", 401],
    ["unavailable", 503],
  ] as const)("is answered after a refresh found the session %s: %i, nothing forwarded", async (outcome, status) => {
    const { calls, fetchImpl } = upstream(() => json({}));
    const failing: ForwardDependencies = { ...deps(fetchImpl), freshSession: async () => outcome };
    await expectNothingForwarded(await forward(request("/bff/identity/me/means"), failing), calls, status);
  });

  it("is answered 503 when the refresh fails unexpectedly, and 500 when a setting is refused, its name logged", async () => {
    const log = vi.spyOn(console, "error").mockImplementation(() => {});
    try {
      for (const [error, status] of [[new Error("database is locked"), 503], [new ServerConfigError("WEB_BASE_URL is not set"), 500]] as const) {
        const { calls, fetchImpl } = upstream(() => json({}));
        const failing: ForwardDependencies = { ...deps(fetchImpl), freshSession: () => Promise.reject(error) };
        await expectNothingForwarded(await forward(request("/bff/api/workspaces"), failing), calls, status);
      }
      expect(log).toHaveBeenCalledWith(expect.stringContaining("WEB_BASE_URL"));
    } finally {
      log.mockRestore();
    }
  });

  it("sends the refreshed session's token, asked for the request's target, and checks the answer for it", async () => {
    const refreshed: Session = { ...session, data: { ...session.data, identity: { value: "a-new-identity-token", expiresAt: NOW + 600_000 } } };
    const asked: string[] = [];
    const freshSession: ForwardDependencies["freshSession"] = async (_, target) => {
      asked.push(target);
      return { session: refreshed };
    };
    const { calls, fetchImpl } = upstream(() => json({ echo: "a-new-identity-token" }));
    const response = await forward(request("/bff/identity/me/means"), { ...deps(fetchImpl), freshSession });
    expect(asked).toEqual(["identity"]);
    expect(new Headers(calls[0].init.headers).get("authorization")).toBe("Bearer a-new-identity-token");
    expect(response.status).toBe(502);
  });
});

describe("the allowlist", () => {
  it.each([
    "/bff/other/workspaces",
    "/bff/API/workspaces",
    "/bff/connect/token",
    "/bff/api",
    "/bff/api/",
    "/bff/api/workspaces/",
    "/bff/api//workspaces",
    "/bff/api/a%2Fb",
    "/bff/api/a%2fb",
    "/bff/api/a%5Cb",
    "/bff/api/%E0%A4%A",
    "/bff/identity/%2e%2e%2Fconnect%2Ftoken",
    "/bff/identity/..%2F..%2Fconnect%2Ftoken",
    "/bffx/api/workspaces",
    "/api/v1/workspaces",
  ])("refuses %s with 404 and forwards nothing", async (path) => {
    const { calls, fetchImpl } = upstream(() => json({}));
    await expectNothingForwarded(await forward(request(path, { method: "POST" }), deps(fetchImpl)), calls, 404);
  });

  it.each([[["."]], [[".."]], [["me", ".."]], [["..", "connect", "token"]], [["a/b"]], [["a\\b"]], [[""]], [[]]])(
    "builds no destination for the decoded segments %j",
    (segments) => {
      const clients = createServerClients({ apiBaseUrl: API, identityBaseUrl: IDENTITY });
      expect(destination("api", segments, "", clients)).toBeUndefined();
      expect(destination("identity", segments, "", clients)).toBeUndefined();
    },
  );

  it("builds every destination under the target's own origin and /api/v1/, each segment encoded", () => {
    const clients = createServerClients({ apiBaseUrl: API, identityBaseUrl: IDENTITY });
    const url = destination("identity", ["me", "contacts", "a b?#"], "?x=1", clients);
    expect(url?.origin).toBe(IDENTITY);
    expect(url?.pathname).toBe("/api/v1/me/contacts/a%20b%3F%23");
    expect(url?.search).toBe("?x=1");
  });
});

// They carry no session, so no proof of the browser's address: the identity host would count them under
// the BFF's (ADR-ARCH-086 decision 1). ASP.NET Core matches routes without regard to letter case, so
// neither does the refusal.
describe("the requests of the identity host's sign-in pages", () => {
  it.each([
    "/bff/identity/sign-in/codes",
    "/bff/identity/Sign-In/codes",
    "/bff/identity/SIGN-IN/stops",
    "/bff/identity/sign-in",
    // Letters that .NET's ignore-case comparison maps to ASCII by their upper case: ſ (U+017F) to S,
    // ı (U+0131) to I.
    "/bff/identity/%C5%BFign-in/codes",
    "/bff/identity/s%C4%B1gn-%C4%B1n/stops",
  ])("refuses POST %s with 404 and forwards nothing, even with the header and an identity token", async (path) => {
    const { calls, fetchImpl } = upstream(() => json({}));
    await expectNothingForwarded(await forward(request(path, { method: "POST", body: "{}" }), deps(fetchImpl)), calls, 404);
  });

  it("refuses them whatever the method", async () => {
    const { calls, fetchImpl } = upstream(() => json({}));
    await expectNothingForwarded(await forward(request("/bff/identity/sign-in/codes"), deps(fetchImpl)), calls, 404);
  });

  it("still forwards another identity request with the same session", async () => {
    const { calls, fetchImpl } = upstream(() => json({}, { status: 201 }));
    const response = await forward(request("/bff/identity/me/contacts", { method: "POST", body: "{}" }), deps(fetchImpl));
    expect(response.status).toBe(201);
    expect(calls.map((call) => call.url)).toEqual([`${IDENTITY}/api/v1/me/contacts`]);
  });
});

// ADR-ARCH-090: a founding goes through its own routes only, with the author's check and a fresh token.
describe("BP001_AC_18: the operations of a founding", () => {
  it.each([
    "/bff/api/organizations",
    "/bff/api/Organizations",
    "/bff/api/ORGANIZATIONS",
    "/bff/api/organ%69zations",
    "/bff/api/organ%C4%B1zation%C5%BF",
    "/bff/api/organizations?x=1",
    "/bff/api/founding-references",
    "/bff/api/Founding-References",
    "/bff/api/founding-reference%C5%BF",
  ])("are refused by the generic forward: POST %s is a 404, nothing forwarded", async (path) => {
    const { calls, fetchImpl } = upstream(() => json({}, { status: 201 }));
    await expectNothingForwarded(await forward(request(path, { method: "POST", body: "{}" }), deps(fetchImpl)), calls, 404);
  });

  it("leave the reads of an organization forwarded", async () => {
    const { calls, fetchImpl } = upstream(() => json({ id: "o1" }));
    expect((await forward(request("/bff/api/organizations/o1"), deps(fetchImpl))).status).toBe(200);
    expect(calls.map((call) => call.url)).toEqual([`${API}/api/v1/organizations/o1`]);
  });
});

describe("the answer", () => {
  it("keeps the status and the JSON body, sets its own content type and no-store, and copies no other header", async () => {
    const { fetchImpl } = upstream(() =>
      json(
        { type: "about:blank", title: "Validation", errors: { name: ["Required."] } },
        { status: 422, headers: { "set-cookie": "upstream=1; Path=/", "x-anything": "value", "www-authenticate": "Bearer" } },
        "application/problem+json",
      ),
    );
    const response = await forward(request("/bff/api/workspaces", { method: "POST", body: "{}" }), deps(fetchImpl));
    expect(response.status).toBe(422);
    expect(response.headers.get("content-type")).toBe("application/problem+json");
    expect(response.headers.get("cache-control")).toBe("no-store");
    expect(response.headers.getSetCookie()).toEqual([]);
    expect([...response.headers.keys()].sort()).toEqual(["cache-control", "content-type"]);
    expect(await response.json()).toEqual({ type: "about:blank", title: "Validation", errors: { name: ["Required."] } });
  });

  it("copies a numeric Retry-After", async () => {
    const { fetchImpl } = upstream(() => json({ title: "Too many" }, { status: 429, headers: { "retry-after": "120" } }));
    const response = await forward(request("/bff/identity/me/contacts", { method: "POST", body: "{}" }), deps(fetchImpl));
    expect(response.status).toBe(429);
    expect(response.headers.get("retry-after")).toBe("120");
  });

  it.each(["Wed, 21 Oct 2026 07:28:00 GMT", "120, 5", "-1", API_TOKEN])("drops the Retry-After %j", async (value) => {
    const { fetchImpl } = upstream(() => json({}, { status: 429, headers: { "retry-after": value } }));
    const response = await forward(request("/bff/api/workspaces"), deps(fetchImpl));
    expect(response.headers.get("retry-after")).toBeNull();
  });

  it("drops a Retry-After that is digits only but holds a token of the session", async () => {
    const { fetchImpl } = upstream(() => json({}, { status: 429, headers: { "retry-after": REFRESH_TOKEN } }));
    const response = await forward(request("/bff/api/workspaces"), deps(fetchImpl));
    expect(response.status).toBe(429);
    expect(response.headers.get("retry-after")).toBeNull();
  });

  it("passes the upstream's JSON bytes unchanged, so no number loses its precision", async () => {
    const body = '{"id":9007199254740993,"amount":12345678901234567.89,"ratio":1.10,"name":"Chantier \\u00e9t\u00e9"}';
    const { fetchImpl } = upstream(() => json(body));
    const response = await forward(request("/bff/api/workspaces"), deps(fetchImpl));
    expect(response.status).toBe(200);
    expect(await response.text()).toBe(body);
  });

  it("answers 502 to a body holding a token outside any string, as a JSON number", async () => {
    const { fetchImpl } = upstream(() => json(`{"n":${REFRESH_TOKEN}}`));
    const response = await forward(request("/bff/api/workspaces"), deps(fetchImpl));
    expect(response.status).toBe(502);
    expect(await response.text()).toBe("");
  });

  it("passes an empty 204", async () => {
    const { fetchImpl } = upstream(() => new Response(null, { status: 204 }));
    const response = await forward(request("/bff/identity/me/sessions/others", { method: "DELETE" }), deps(fetchImpl));
    expect(response.status).toBe(204);
    expect(await response.text()).toBe("");
  });

  it("never carries a token in a header, whatever the upstream sends", async () => {
    const { fetchImpl } = upstream(() =>
      json({ ok: true }, { headers: { "x-anything": API_TOKEN, "set-cookie": `t=${IDENTITY_TOKEN}`, authorization: `Bearer ${API_TOKEN}` } }),
    );
    const response = await forward(request("/bff/api/workspaces"), deps(fetchImpl));
    expect(response.status).toBe(200);
    for (const [, value] of response.headers) {
      for (const token of [API_TOKEN, IDENTITY_TOKEN, REFRESH_TOKEN]) expect(value).not.toContain(token);
    }
  });

  const escaped = (value: string) => [...value].map((c) => `\\u${c.charCodeAt(0).toString(16).padStart(4, "0")}`).join("");

  it.each([
    ["the API token as a value", JSON.stringify({ token: API_TOKEN })],
    ["the identity token deep in an array", JSON.stringify({ a: [{ b: [IDENTITY_TOKEN] }] })],
    ["the refresh token as a value", JSON.stringify({ r: REFRESH_TOKEN })],
    ["a token inside a longer string", JSON.stringify({ header: `Bearer ${API_TOKEN}` })],
    ["a token as a key", JSON.stringify({ [API_TOKEN]: 1 })],
    ["a token inside a longer key", JSON.stringify({ [`key-${IDENTITY_TOKEN}-end`]: 1 })],
    ["a token written with \\u escapes", `{"token":"${escaped(API_TOKEN)}"}`],
    ["a token as a whole JSON string", JSON.stringify(API_TOKEN)],
    ["a token as a key written with \\u escapes", `{"${escaped(IDENTITY_TOKEN)}":1}`],
    // JSON.parse keeps the last of duplicate members: an earlier one is still in the bytes sent.
    ["a token in an escaped member a later duplicate hides", `{"t":"${escaped(API_TOKEN)}","t":"safe"}`],
    ["a token in an escaped key a later duplicate hides", `{"a":{"${escaped(REFRESH_TOKEN)}x":1},"a":{}}`],
  ])("answers 502 to a body holding %s, and the token never reaches the browser", async (_, body) => {
    const { fetchImpl } = upstream(() => json(body));
    const response = await forward(request("/bff/api/workspaces"), deps(fetchImpl));
    expect(response.status).toBe(502);
    const text = await response.text();
    expect(text).toBe("");
  });

  it.each([
    ["text/html", "<html>proxy error</html>"],
    ["text/plain", "error"],
    ["application/octet-stream", "\u0000\u0001"],
    ["", "{}"],
    ["application/json", "{not json"],
    ["application/json", "�"],
  ])("answers 502 to a %j body that is not JSON it can check", async (contentType, body) => {
    const { fetchImpl } = upstream(() => new Response(body, { headers: contentType ? { "content-type": contentType } : {} }));
    const response = await forward(request("/bff/api/workspaces"), deps(fetchImpl));
    expect(response.status).toBe(502);
    expect(await response.text()).toBe("");
  });

  it("answers 502 when the upstream cannot be reached or redirects", async () => {
    const { fetchImpl } = upstream(() => {
      throw new TypeError("fetch failed: redirect mode is set to error");
    });
    const response = await forward(request("/bff/api/workspaces"), deps(fetchImpl));
    expect(response.status).toBe(502);
    expect(await response.text()).toBe("");
  });
});

// The route file wires the cookie, the store and the clients from the environment.
describe("the route handler", () => {
  let dir: string;

  beforeEach(() => {
    dir = mkdtempSync(join(tmpdir(), "bff-route-"));
    vi.stubEnv("API_BASE_URL", API);
    vi.stubEnv("IDENTITY_BASE_URL", IDENTITY);
    vi.stubEnv("SESSION_DATABASE_PATH", join(dir, "sessions.db"));
  });

  afterEach(() => {
    vi.unstubAllEnvs();
    vi.unstubAllGlobals();
    rmSync(dir, { recursive: true, force: true });
  });

  it("forwards with the session the cookie names, and refuses a request without it", async () => {
    vi.resetModules();
    const { sessionStore, closeSessionStore } = await import("../../src/server/session");
    const route = await import("../../src/app/bff/[target]/[...path]/route");
    const { calls, fetchImpl } = upstream(() => json({ status: "ok" }));
    vi.stubGlobal("fetch", fetchImpl);
    try {
      const created = sessionStore().create({ api: { value: API_TOKEN, expiresAt: Date.now() + 600_000 } });

      const signedIn = await route.GET(
        new NextRequest(`https://web.example.test/bff/api/ping`, { headers: { cookie: `__Host-Http-session=${created.id}` } }),
      );
      expect(signedIn.status).toBe(200);
      expect(calls.map((call) => call.url)).toEqual([`${API}/api/v1/ping`]);
      expect(new Headers(calls[0].init.headers).get("authorization")).toBe(`Bearer ${API_TOKEN}`);

      const anonymous = await route.GET(new NextRequest(`https://web.example.test/bff/api/ping`));
      expect(anonymous.status).toBe(401);
      const unknown = await route.GET(
        new NextRequest(`https://web.example.test/bff/api/ping`, { headers: { cookie: `__Host-Http-session=${"x".repeat(43)}` } }),
      );
      expect(unknown.status).toBe(401);
      const withoutHeader = await route.POST(
        new NextRequest(`https://web.example.test/bff/api/workspaces`, {
          method: "POST",
          body: "{}",
          headers: { cookie: `__Host-Http-session=${created.id}` },
        }),
      );
      expect(withoutHeader.status).toBe(403);
      expect(calls).toHaveLength(1);
    } finally {
      closeSessionStore();
    }
  });

  // ADR-ARCH-086 decision 1 through the route file itself: the cookie, the store and the clients
  // from the environment, as the built server wires them.
  it("forwards a code request through the route with the proof of the browser's address, and refuses the sign-in pages' own", async () => {
    vi.resetModules();
    const { sessionStore, closeSessionStore } = await import("../../src/server/session");
    const route = await import("../../src/app/bff/[target]/[...path]/route");
    vi.stubEnv("WEB_KNOWN_PROXY", PROXY);
    vi.stubEnv("IDENTITY_CLIENT_PRIVATE_KEY", KEYS.privatePem);
    vi.stubEnv("WEB_BASE_URL", "https://web.example.test");
    const { calls, fetchImpl } = upstream(() => new Response(null, { status: 202 }));
    vi.stubGlobal("fetch", fetchImpl);
    try {
      const created = sessionStore().create({ identity: { value: IDENTITY_TOKEN, expiresAt: Date.now() + 600_000 } });
      const headers = { cookie: `__Host-Http-session=${created.id}`, "X-CSRF": "1", "content-type": "application/json" };

      const ask = (path: string, peer = PROXY) =>
        fromConnection({ peer, forwardedFor: `6.6.6.6, ${ADDRESS}` }, () =>
          route.POST(new NextRequest(`https://web.example.test/bff/identity/${path}`, { method: "POST", headers, body: "{}" })),
        );
      await expectNothingForwarded(await ask("sign-in/codes"), calls, 404);
      await expectNothingForwarded(await ask("me/codes", "192.0.2.2"), calls, 503);

      expect((await ask("me/codes")).status).toBe(202);
      expect(calls.map((call) => call.url)).toEqual([`${IDENTITY}/api/v1/me/codes`]);
      const sent = new Headers(calls[0].init.headers);
      expect(sent.get("authorization")).toBe(`Bearer ${IDENTITY_TOKEN}`);
      expect(JSON.parse(Buffer.from(sent.get(PROOF)!.split(".")[1], "base64url").toString())).toMatchObject({ client_address: ADDRESS, aud: `${IDENTITY}/` });
    } finally {
      closeSessionStore();
    }
  });
});
