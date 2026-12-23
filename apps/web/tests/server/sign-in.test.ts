import { mkdtempSync, readdirSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

import { DatabaseSync } from "node:sqlite";

import { NextRequest } from "next/server";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { GET as callback } from "../../src/app/bff/sign-in/callback/route";
import { GET as complete } from "../../src/app/bff/sign-in/complete/route";
import { POST as start } from "../../src/app/bff/sign-in/route";
import { GET as forwarded } from "../../src/app/bff/[target]/[...path]/route";
import { closeSessionStore, sessionStore } from "../../src/server/session";
import { signInBucket } from "../../src/server/session/store";
import { BROWSER, type Connection, fromConnection, PROXY } from "../support/connection";
import { API, fakeHost, IDENTITY, KEYS, parseSetCookie, REDIRECT_URI, WEB } from "../support/sign-in";

// The sign-in round trip through the BFF's Route Handlers (BP-002 TSK-2, contract.md §3.1,
// ADR-ARCH-059 decision 6), with a fake identity host in place of `fetch`.

const LOGIN = "__Host-Http-login";
const SESSION = "__Host-Http-session";
const FAILED = `${WEB}/sign-in?issue=failed`;

let dir: string;
let host: ReturnType<typeof fakeHost>;
let log: ReturnType<typeof vi.spyOn>;
let browser: Map<string, string>;
/** When the browser drops each cookie. */
let expiries: Map<string, number>;
/** Every answer the browser received, as text: status, headers and body. */
let answers: string[];
let connection: Connection;

beforeEach(() => {
  dir = mkdtempSync(join(tmpdir(), "bff-sign-in-"));
  host = fakeHost();
  browser = new Map();
  expiries = new Map();
  answers = [];
  connection = {};
  vi.stubEnv("API_BASE_URL", API);
  vi.stubEnv("IDENTITY_BASE_URL", IDENTITY);
  vi.stubEnv("SESSION_DATABASE_PATH", join(dir, "sessions.db"));
  vi.stubEnv("WEB_BASE_URL", WEB);
  vi.stubEnv("IDENTITY_CLIENT_PRIVATE_KEY", KEYS.privatePem);
  vi.stubEnv("WEB_KNOWN_PROXY", PROXY);
  vi.stubGlobal("fetch", host.asFetch());
  log = vi.spyOn(console, "error").mockImplementation(() => {});
});

afterEach(() => {
  closeSessionStore();
  vi.useRealTimers();
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  rmSync(dir, { recursive: true, force: true });
});

/** The browser: sends the cookies it holds, and keeps those it is given until they expire. */
async function visit(handler: (request: NextRequest) => Promise<Response>, url: string, init: { method?: string; headers?: Record<string, string> } = {}) {
  for (const [name, at] of expiries) if (at <= Date.now()) browser.delete(name);
  const cookie = [...browser].map(([name, value]) => `${name}=${value}`).join("; ");
  const response = await fromConnection(connection, () =>
    handler(new NextRequest(new URL(url, WEB), { ...init, headers: { ...(cookie && { cookie }), ...init.headers } })),
  );
  for (const line of response.headers.getSetCookie()) {
    const { name, value, attributes } = parseSetCookie(line);
    expiries.delete(name);
    if (attributes.get("max-age") === "0") browser.delete(name);
    else {
      browser.set(name, value);
      expiries.set(name, Date.now() + Number(attributes.get("max-age")) * 1000);
    }
  }
  expect(response.headers.get("cache-control")).toBe("no-store");
  answers.push(`${response.status}\n${[...response.headers].join("\n")}\n${await response.clone().text()}`);
  return response;
}

const ask = () => visit(start, "/bff/sign-in", { method: "POST", headers: { "X-CSRF": "1" } });

/** Asks to sign in, then signs in on the identity host's pages: the callback's URL. */
async function toCallback(): Promise<URL> {
  const { authorizationUrl } = (await (await ask()).json()) as { authorizationUrl: string };
  const { status, headers } = await host.handle({ method: "GET", url: authorizationUrl, headers: new Headers(), body: "" });
  expect(status).toBe(302);
  return new URL(headers.location);
}

async function signIn() {
  expect((await visit(callback, (await toCallback()).href)).headers.get("location")).toBe(`${WEB}/sign-in/complete`);
  return visit(complete, "/bff/sign-in/complete");
}

function stored() {
  return sessionStore().read(browser.get(SESSION) ?? "");
}

describe("asking to sign in", () => {
  it("answers the authorization URL: the code flow with PKCE, offline_access api identity and never sync", async () => {
    const response = await ask();
    expect(response.status).toBe(200);
    const body = await response.json();
    expect(Object.keys(body)).toEqual(["authorizationUrl"]);
    const url = new URL(body.authorizationUrl);
    expect(url.origin + url.pathname).toBe(`${IDENTITY}/connect/authorize`);
    const { state, code_challenge, ...rest } = Object.fromEntries(url.searchParams);
    expect(rest).toEqual({
      response_type: "code",
      client_id: "saasbtp-web",
      redirect_uri: REDIRECT_URI,
      scope: "offline_access api identity",
      code_challenge_method: "S256",
    });
    expect(state).toMatch(/^[A-Za-z0-9_-]{43}$/);
    expect(code_challenge).toMatch(/^[A-Za-z0-9_-]{43}$/);
  });

  it("holds the transaction on the server, under a Secure, HttpOnly, SameSite=Lax cookie that carries its identifier only", async () => {
    const response = await ask();
    const lines = response.headers.getSetCookie();
    expect(lines).toHaveLength(1);
    const { name, value, attributes } = parseSetCookie(lines[0]);
    expect(name).toBe(LOGIN);
    expect(attributes.get("samesite")?.toLowerCase()).toBe("lax");
    expect(attributes.get("path")).toBe("/");
    expect([...attributes.keys()].sort()).toEqual(["expires", "httponly", "max-age", "path", "samesite", "secure"]);
    expect(value).toMatch(/^[A-Za-z0-9_-]{43}$/);
    const { authorizationUrl } = await response.json();
    expect(authorizationUrl).not.toContain(value);
    expect(host.tokenRequests).toEqual([]);
  });

  it("is refused without the CSRF header", async () => {
    const response = await visit(start, "/bff/sign-in", { method: "POST" });
    expect(response.status).toBe(403);
    expect(browser.size).toBe(0);
  });

  it.each([
    ["WEB_BASE_URL", undefined],
    ["WEB_KNOWN_PROXY", undefined],
    ["WEB_KNOWN_PROXY", "not-an-address"],
    ["IDENTITY_CLIENT_PRIVATE_KEY", undefined],
    ["IDENTITY_CLIENT_PRIVATE_KEY", KEYS.privatePem.replace("PRIVATE", "SECRET")],
  ])("is a 500 with no body when %s is missing or refused, named in the log and never shown", async (name, value) => {
    vi.stubEnv(name, value);
    const response = await ask();
    expect(response.status).toBe(500);
    expect(await response.text()).toBe("");
    const text = log.mock.calls.flat().map(String).join("\n");
    expect(text).toContain(name);
    expect(text).not.toContain(KEYS.privatePem.split("\n")[1]);
  });
});

describe("the sign-ins an address starts (ADR-ARCH-086 decision 2)", () => {
  const rows = () => {
    const db = new DatabaseSync(join(dir, "sessions.db"));
    try {
      return Number(db.prepare("select count(*) as n from logins").get()!.n);
    } finally {
      db.close();
    }
  };

  async function expectNothingStarted(response: Response, status: number, kept: number) {
    expect(response.status).toBe(status);
    expect(await response.text()).toBe("");
    expect(response.headers.getSetCookie()).toEqual([]);
    expect(rows()).toBe(kept);
  }

  it("are refused past 200 at once: 429, when to ask again, nothing kept and no cookie; another address starts", async () => {
    vi.useFakeTimers({ toFake: ["Date"] });
    for (let n = 0; n < 200; n++) expect((await ask()).status).toBe(200);
    const refused = await ask();
    expect(refused.headers.get("retry-after")).toBe("18");
    await expectNothingStarted(refused, 429, 200);
    vi.setSystemTime(Date.now() + 17_500);
    expect((await ask()).headers.get("retry-after")).toBe("1");

    // The same address written otherwise, and one the visitor forges, change nothing.
    for (const forwardedFor of [`::ffff:${BROWSER}`, `6.6.6.6, ${BROWSER}`]) {
      connection = { forwardedFor };
      expect((await ask()).status).toBe(429);
    }
    // Another address, of another counter under this run's key.
    const own = signInBucket(BROWSER, KEYS.privateKey);
    const other = ["2001:db8::23", "2001:db8::24"].find((address) => signInBucket(address, KEYS.privateKey) !== own);
    connection = { forwardedFor: other };
    expect((await ask()).status).toBe(200);
    const files = readdirSync(dir).map((name) => readFileSync(join(dir, name)).toString("latin1"));
    for (const text of files) expect(text).not.toContain(BROWSER);
  });

  it.each([
    ["from a peer that is not the proxy", { peer: "192.0.2.2" }],
    ["without the browser's address", { forwardedFor: [] }],
    ["with a last value that is not an address", { forwardedFor: `${BROWSER}, unknown` }],
  ])("are refused %s: 503, nothing kept and no cookie", async (_, from) => {
    await ask();
    connection = from;
    await expectNothingStarted(await ask(), 503, 1);
  });

  it("are a 503 without a cookie when the transaction cannot be kept", async () => {
    await ask();
    const db = new DatabaseSync(join(dir, "sessions.db"));
    db.exec("create trigger refuse before insert on logins begin select raise(abort, 'forced'); end");
    db.close();
    await expectNothingStarted(await ask(), 503, 1);
  });
});

describe("a sign-in round trip", () => {
  it("ends signed in, the tokens in the server-side session only", async () => {
    const response = await signIn();
    expect(response.status).toBe(303);
    expect(response.headers.get("location")).toBe(`${WEB}/`);
    expect([...browser.keys()]).toEqual([SESSION]);

    const data = stored()!.data;
    expect(host.issued).toContain(data.api?.value);
    expect(host.issued).toContain(data.refreshToken);
    // Neither an answer, a cookie nor a URL the browser saw holds a token; nor does the file.
    const [, ...tokens] = host.issued;
    const file = Buffer.concat(readdirSync(dir).map((name) => readFileSync(join(dir, name))));
    for (const token of tokens) {
      expect(answers.join("\n")).not.toContain(token);
      expect([...browser.values()].join("\n")).not.toContain(token);
      expect(file.includes(token)).toBe(false);
    }
    expect(host.tokenRequests).toEqual([{ grant: "authorization_code", scope: null, status: 200 }]);
    expect(log).not.toHaveBeenCalled();
  });

  it("sets the session cookie at the last step only, and clears the login cookie there", async () => {
    const back = await visit(callback, (await toCallback()).href);
    expect(back.headers.getSetCookie().map((line) => parseSetCookie(line).name)).toEqual([LOGIN]);
    const done = await visit(complete, "/bff/sign-in/complete");
    const cookies = new Map(done.headers.getSetCookie().map((line) => [parseSetCookie(line).name, parseSetCookie(line).attributes]));
    expect(cookies.get(LOGIN)?.get("max-age")).toBe("0");
    expect(cookies.get(SESSION)?.get("samesite")?.toLowerCase()).toBe("strict");
  });

  it("then forwards to the identity host with a token obtained by scope=identity, and to the API", async () => {
    await signIn();
    expect((await visit(forwarded, "/bff/identity/me/means")).status).toBe(200);
    expect((await visit(forwarded, "/bff/api/workspaces")).status).toBe(200);
    expect(host.tokenRequests.map((r) => [r.grant, r.scope])).toEqual([
      ["authorization_code", null],
      ["refresh_token", "identity"],
    ]);
  });

  it("ends the session and answers 401 when the refresh is refused, and the person can sign in again", async () => {
    await signIn();
    host.endSessions();
    expect((await visit(forwarded, "/bff/identity/me/means")).status).toBe(401);
    expect(stored()).toBeUndefined();
    await signIn();
    expect(stored()).toBeDefined();
  });

  it("replaces the session of a person signing in again", async () => {
    await signIn();
    const former = browser.get(SESSION)!;
    await signIn();
    expect(browser.get(SESSION)).not.toBe(former);
    expect(sessionStore().read(former)).toBeUndefined();
    expect(stored()).toBeDefined();
  });

  it("goes to the first page when its last step is asked again", async () => {
    await signIn();
    const session = browser.get(SESSION);
    const again = await visit(complete, "/bff/sign-in/complete");
    expect(again.headers.get("location")).toBe(`${WEB}/`);
    expect(browser.get(SESSION)).toBe(session);
  });

  // The person follows the page's link, or reloads, before the first answer has come.
  it("gives the same session when its last step is asked again and the first answer was lost", async () => {
    await signIn();
    const former = browser.get(SESSION)!;
    await visit(callback, (await toCallback()).href);
    const before = new Map(browser);
    await visit(complete, "/bff/sign-in/complete");
    const created = browser.get(SESSION);
    expect(created).not.toBe(former);
    for (let again = 0; again < 2; again++) {
      browser = new Map(before);
      expect((await visit(complete, "/bff/sign-in/complete")).headers.get("location")).toBe(`${WEB}/`);
      expect(browser.get(SESSION)).toBe(created);
      expect(browser.has(LOGIN)).toBe(false);
    }
  });

  it("does not give a session that has ended since", async () => {
    await visit(callback, (await toCallback()).href);
    const before = new Map(browser);
    await visit(complete, "/bff/sign-in/complete");
    sessionStore().delete(browser.get(SESSION)!);
    browser = new Map(before);
    expect((await visit(complete, "/bff/sign-in/complete")).headers.get("location")).toBe(FAILED);
  });

  // A shared computer: the browser still holds person A's session while person B signs in.
  describe("person B's last step, asked too late,", () => {
    const MINUTE = 60_000;

    it.each([
      ["just after its tokens have expired", 5 * MINUTE + 1],
      ["on the last day of person A's session", 29 * 24 * 60 * MINUTE],
    ])("is a failed sign-in and never person A's session, %s", async (_, late) => {
      vi.useFakeTimers({ toFake: ["Date"] });
      await signIn();
      const personA = browser.get(SESSION)!;
      await visit(callback, (await toCallback()).href);
      vi.setSystemTime(Date.now() + late);
      expect(sessionStore().read(personA)).toBeDefined();
      const answer = await visit(complete, "/bff/sign-in/complete");
      expect(answer.headers.get("location")).toBe(FAILED);
      expect(browser.has(LOGIN)).toBe(false);
    });

    it("is a failed sign-in when the session it created has ended since", async () => {
      await signIn();
      const personA = browser.get(SESSION)!;
      await visit(callback, (await toCallback()).href);
      const before = new Map(browser);
      vi.spyOn(sessionStore(), "delete").mockImplementationOnce(() => {
        throw new Error("database is locked");
      });
      await visit(complete, "/bff/sign-in/complete");
      sessionStore().delete(browser.get(SESSION)!);
      browser = new Map(before);
      expect(sessionStore().read(personA)).toBeDefined();
      expect((await visit(complete, "/bff/sign-in/complete")).headers.get("location")).toBe(FAILED);
    });
  });

  it("succeeds even when the former session cannot be deleted", async () => {
    await signIn();
    vi.spyOn(sessionStore(), "delete").mockImplementationOnce(() => {
      throw new Error("database is locked");
    });
    expect((await signIn()).headers.get("location")).toBe(`${WEB}/`);
    expect(stored()).toBeDefined();
  });

  it("redirects to the configured origin, whatever Host the request names", async () => {
    const url = await toCallback();
    const response = await visit(callback, url.href.replace(WEB, "https://evil.example.test"), { headers: { host: "evil.example.test", "x-forwarded-host": "evil.example.test" } });
    expect(response.headers.get("location")).toBe(`${WEB}/sign-in/complete`);
  });
});

describe("a callback refused", () => {
  async function expectFailed(url: URL, exchanges = 0) {
    const response = await visit(callback, url.href);
    expect(response.status).toBe(303);
    expect(response.headers.get("location")).toBe(FAILED);
    expect(browser.has(LOGIN)).toBe(false);
    expect(browser.has(SESSION)).toBe(false);
    expect(host.tokenRequests).toHaveLength(exchanges);
  }

  it.each([
    ["a wrong state", (url: URL) => url.searchParams.set("state", "x".repeat(43))],
    ["a state of another length", (url: URL) => url.searchParams.set("state", "x")],
    ["no state", (url: URL) => url.searchParams.delete("state")],
    ["no code", (url: URL) => url.searchParams.delete("code")],
    ["an error", (url: URL) => url.searchParams.set("error", "access_denied")],
  ])("with %s: nothing is exchanged, and the cookie is cleared", async (_, change) => {
    const url = await toCallback();
    change(url);
    await expectFailed(url);
  });

  it("without the transaction's cookie, or with one that names none", async () => {
    const url = await toCallback();
    browser.clear();
    await expectFailed(url);
    browser.set(LOGIN, "A".repeat(43));
    await expectFailed(url);
  });

  it("when it is replayed: a transaction serves once", async () => {
    const url = await toCallback();
    const login = browser.get(LOGIN)!;
    await visit(callback, url.href);
    browser.set(LOGIN, login);
    await expectFailed(url, 1);
  });

  it("when the identity host refuses the code", async () => {
    const url = await toCallback();
    url.searchParams.set("code", "another");
    await expectFailed(url, 1);
  });

  it.each(["offline_access api", "api identity", "offline_access api identity sync"])("when the exchange grants %j", async (scope) => {
    host.grant(scope);
    await expectFailed(await toCallback(), 1);
  });
});

describe("the last step", () => {
  it("creates no session while the sign-in is still in progress, and does not end it", async () => {
    const url = await toCallback();
    const login = browser.get(LOGIN)!;
    expect((await visit(complete, "/bff/sign-in/complete")).headers.get("location")).toBe(FAILED);
    expect(browser.has(SESSION)).toBe(false);
    browser.set(LOGIN, login);
    expect((await visit(callback, url.href)).headers.get("location")).toBe(`${WEB}/sign-in/complete`);
  });

  it("creates no session without the callback", async () => {
    expect((await visit(complete, "/bff/sign-in/complete")).headers.get("location")).toBe(FAILED);
    expect(browser.size).toBe(0);
  });
});
