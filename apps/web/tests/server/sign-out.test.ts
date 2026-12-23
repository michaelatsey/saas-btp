import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

import { NextRequest } from "next/server";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { DELETE as forwardedDelete, GET as forwarded } from "../../src/app/bff/[target]/[...path]/route";
import { POST } from "../../src/app/bff/sign-out/route";
import { freshSession } from "../../src/server/bff/refresh";
import { signOut } from "../../src/server/bff/sign-out";
import { tokenEndpoint } from "../../src/server/bff/token-endpoint";
import { closeSessionStore, sessionStore } from "../../src/server/session";
import { openSessionStore } from "../../src/server/session/store";
import { createBrowser } from "../support/browser";
import { BROWSER, PROXY } from "../support/connection";
import { API, fakeHost, IDENTITY, KEYS, parseSetCookie, WEB } from "../support/sign-in";

// Signing out and ending every other session through the BFF's Route Handlers (BP-002 TSK-10,
// contract.md §3.2), with a fake identity host in place of `fetch`.

const LOGIN = "__Host-Http-login";
const SESSION = "__Host-Http-session";
const CSRF = { "X-CSRF": "1" };
const OWN = "/api/v1/me/sessions/current";

let dir: string;
let host: ReturnType<typeof fakeHost>;
let log: ReturnType<typeof vi.spyOn>;
let browser: ReturnType<typeof createBrowser>;

beforeEach(() => {
  dir = mkdtempSync(join(tmpdir(), "bff-sign-out-"));
  host = fakeHost();
  browser = createBrowser(host);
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
  vi.restoreAllMocks();
  closeSessionStore();
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
  rmSync(dir, { recursive: true, force: true });
});

const leave = (from = browser, limitMs?: number) =>
  from.visit(limitMs === undefined ? POST : (request) => signOut(request, limitMs), "/bff/sign-out", { method: "POST", headers: CSRF });
const means = (from = browser) => from.visit(forwarded, "/bff/identity/me/means");
const endOthers = (from = browser) => from.visit(forwardedDelete, "/bff/identity/me/sessions/others", { method: "DELETE", headers: CSRF });

/** Signed in, with the session's identifier and what it holds. */
async function signedIn(from = browser) {
  await from.signIn();
  const id = from.cookies.get(SESSION)!;
  return { id, data: sessionStore().read(id)!.data };
}

/** The identity host's sign-out answers `answer` instead; everything else is the fake host's. */
function onSignOut(answer: (request: Request) => Response | Promise<Response>) {
  const real = host.asFetch();
  vi.stubGlobal("fetch", async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = new Request(input, init);
    return new URL(request.url).pathname === OWN ? answer(request) : real(input, init);
  });
}

const unreachable = () => {
  throw new TypeError("fetch failed");
};

function gate() {
  let open!: () => void;
  const opened = new Promise<void>((resolve) => (open = resolve));
  return { open, opened };
}

/** No token the host issued is in the answer, nor in the log. */
async function expectNoToken(response: Response) {
  const text = [[...response.headers].join("\n"), await response.clone().text(), log.mock.calls.flat().map(String).join("\n")].join("\n");
  for (const secret of host.issued) expect(text).not.toContain(secret);
}

describe("signing out", () => {
  it("ends the session on the identity host and the BFF's, and the cookie no longer reaches a session", async () => {
    const other = createBrowser(host);
    await other.signIn();
    const { id, data } = await signedIn();

    const response = await leave();
    expect(response.status).toBe(200);
    expect(await response.clone().json()).toEqual({ identityHost: "ended" });
    expect(response.headers.get("cache-control")).toBe("no-store");
    await expectNoToken(response);
    const cleared = new Map(response.headers.getSetCookie().map((line) => [parseSetCookie(line).name, parseSetCookie(line)]));
    expect([...cleared.keys()].sort()).toEqual([LOGIN, SESSION]);
    expect(cleared.get(SESSION)!.value).toBe("");
    expect(cleared.get(SESSION)!.attributes.get("max-age")).toBe("0");
    for (const name of ["secure", "httponly"]) expect(cleared.get(SESSION)!.attributes.has(name)).toBe(true);
    expect(cleared.get(SESSION)!.attributes.get("path")).toBe("/");

    expect(host.sessionsEnded()).toBe(1);
    expect(await tokenEndpoint().refresh(data.refreshToken!)).toEqual({ failure: "refused" });
    expect(sessionStore().read(id)).toBeUndefined();
    browser.cookies.set(SESSION, id);
    expect((await means()).status).toBe(401);
    // This device only.
    expect((await means(other)).status).toBe(200);
  });

  it("tells the identity host the browser's address", async () => {
    await signedIn();
    await leave();
    expect(host.personRequests).toEqual([{ method: "DELETE", url: OWN, address: BROWSER }]);
  });

  // ADR-ARCH-086 decision 1: without the proof, no call to the identity host, a refresh included.
  it.each([
    ["the address is not known", () => void (browser.connection.peer = "192.0.2.2")],
    ["the setting is missing", () => void vi.stubEnv("WEB_KNOWN_PROXY", undefined)],
    ["the key is missing", () => void vi.stubEnv("IDENTITY_CLIENT_PRIVATE_KEY", undefined)],
  ])("asks the identity host nothing when %s: the session here is over all the same, unconfirmed", async (_, fault) => {
    const { id } = await signedIn();
    const [asked, refreshes] = [host.personRequests.length, host.tokenRequests.length];
    fault();
    const response = await leave();
    expect(response.status).toBe(200);
    expect(await response.json()).toEqual({ identityHost: "unconfirmed" });
    expect([...browser.cookies.keys()]).toEqual([]);
    expect(response.headers.getSetCookie().map((line) => parseSetCookie(line).name).sort()).toEqual([LOGIN, SESSION]);
    expect(sessionStore().read(id)).toBeUndefined();
    expect([host.personRequests.length, host.tokenRequests.length]).toEqual([asked, refreshes]);
    expect(host.sessionsEnded()).toBe(0);
  });

  it("is still a 503 when, the address unknown, the session cannot be deleted", async () => {
    await signedIn();
    browser.connection.peer = "192.0.2.2";
    vi.spyOn(sessionStore(), "delete").mockImplementation(() => {
      throw new Error("database is locked");
    });
    const response = await leave();
    expect(response.status).toBe(503);
    expect(await response.json()).toEqual({ identityHost: "unconfirmed" });
    expect(host.personRequests).toEqual([]);
  });

  it("is refused without the CSRF header, and the person stays signed in", async () => {
    const { id } = await signedIn();
    const response = await browser.visit(POST, "/bff/sign-out", { method: "POST" });
    expect(response.status).toBe(403);
    expect(browser.cookies.get(SESSION)).toBe(id);
    expect((await means()).status).toBe(200);
  });

  // A cookie without its session may be what a former sign-out left, its answer lost: nothing says that
  // the identity host confirmed that one.
  it.each([
    ["no cookie", undefined, "none"],
    ["a cookie that names no session", "A".repeat(43), "unconfirmed"],
    ["a malformed cookie", "x", "unconfirmed"],
  ])("with %s has no session to end: the cookie is cleared, and the identity host is not asked", async (_, value, identityHost) => {
    const fetched = vi.fn();
    vi.stubGlobal("fetch", fetched);
    if (value) browser.cookies.set(SESSION, value);
    const response = await leave();
    expect(response.status).toBe(200);
    expect(await response.clone().json()).toEqual({ identityHost });
    expect(browser.cookies.size).toBe(0);
    expect(fetched).not.toHaveBeenCalled();
  });

  it.each<[string, () => void, string]>([
    ["cannot be reached at all", () => vi.stubGlobal("fetch", async () => unreachable()), "no token"],
    ["cannot be reached for the sign-out", () => onSignOut(unreachable), "no answer"],
    ["answers 503", () => onSignOut(() => new Response("busy", { status: 503 })), "503"],
    ["answers 401", () => onSignOut(() => new Response(null, { status: 401 })), "401"],
    ["answers 200", () => onSignOut(() => Response.json({})), "200"],
    ["cannot be asked, a setting missing", () => vi.stubEnv("IDENTITY_CLIENT_PRIVATE_KEY", undefined), "IDENTITY_CLIENT_PRIVATE_KEY"],
  ])("ends the BFF's session and clears the cookie when the identity host %s", async (_, given, logged) => {
    const { id } = await signedIn();
    given();
    const response = await leave();
    expect(response.status).toBe(200);
    expect(await response.clone().json()).toEqual({ identityHost: "unconfirmed" });
    expect(browser.cookies.size).toBe(0);
    expect(sessionStore().read(id)).toBeUndefined();
    expect(log.mock.calls.flat().map(String).filter((line: string) => line.startsWith("Sign-out:")).join("\n")).toContain(logged);
    await expectNoToken(response);
  });

  it("does not wait past its limit for an identity host that never answers", async () => {
    const { id } = await signedIn();
    onSignOut(() => new Promise<Response>(() => {}));
    const response = await leave(browser, 50);
    expect(await response.clone().json()).toEqual({ identityHost: "unconfirmed" });
    expect(browser.cookies.size).toBe(0);
    expect(sessionStore().read(id)).toBeUndefined();
  });

  it("is confirmed when the identity host refuses the refresh: the session was over there", async () => {
    const { id } = await signedIn();
    host.endSessions();
    const response = await leave();
    expect(response.status).toBe(200);
    expect(await response.clone().json()).toEqual({ identityHost: "ended" });
    expect(browser.cookies.size).toBe(0);
    expect(sessionStore().read(id)).toBeUndefined();
  });

  it("is not confirmed by the disappearance of the session while it waits for a refresh lease", async () => {
    const { id } = await signedIn();
    expect(sessionStore().acquireLease(id, "another request", 25_000)).toBe(true);
    const leaving = leave();
    await new Promise((resolve) => setTimeout(resolve, 20));
    sessionStore().delete(id);
    const response = await leaving;
    expect(response.status).toBe(200);
    expect(await response.clone().json()).toEqual({ identityHost: "unconfirmed" });
    expect(host.sessionsEnded()).toBe(0);
  });

  it("asked again after its answer was lost still says that the identity host did not confirm it", async () => {
    const { id } = await signedIn();
    onSignOut(unreachable);
    await leave();
    browser.cookies.set(SESSION, id);
    expect(await (await leave()).json()).toEqual({ identityHost: "unconfirmed" });
    expect(browser.cookies.size).toBe(0);
  });

  it("asked twice at once, the identity host unreachable, is confirmed to neither", async () => {
    const { id } = await signedIn();
    const second = createBrowser(host);
    second.cookies.set(SESSION, id);
    vi.stubGlobal("fetch", async () => {
      await new Promise((resolve) => setTimeout(resolve, 30));
      return unreachable();
    });
    const answers = await Promise.all([leave(), leave(second)]);
    for (const response of answers) expect(await response.clone().json()).toEqual({ identityHost: "unconfirmed" });
    expect(sessionStore().read(id)).toBeUndefined();
  });
});

describe("signing out while a refresh is in progress", () => {
  /** Holds the refresh once the host has granted it: its new tokens arrive after the sign-out. */
  function heldRefresh() {
    const { open, opened } = gate();
    const { open: granted, opened: grantedOnce } = gate();
    host.intercept(async (proceed: () => unknown) => {
      const answer = proceed();
      granted();
      await opened;
      return answer;
    });
    return { open, grantedOnce };
  }

  /** The session's API token has expired, so that the next call to the API refreshes it. */
  async function withExpiredToken(identity: boolean) {
    const { id } = await signedIn();
    if (identity) await means();
    const { data } = sessionStore().read(id)!;
    sessionStore().update(id, { ...data, api: { ...data.api!, expiresAt: Date.now() } });
    return id;
  }

  it.each([
    ["which holds the lease past the limit", false, "unconfirmed"],
    ["when an identity token is at hand", true, "ended"],
  ])("does not bring the session back, %s", async (_, identity, expected) => {
    const id = await withExpiredToken(identity);
    const { open, grantedOnce } = heldRefresh();
    const refreshing = createBrowser(host);
    refreshing.cookies.set(SESSION, id);
    const call = refreshing.visit(forwarded, "/bff/api/workspaces");
    await grantedOnce;

    const response = await leave(browser, 150);
    expect(response.status).toBe(200);
    expect(await response.clone().json()).toEqual({ identityHost: expected });
    expect(browser.cookies.size).toBe(0);

    open();
    expect((await call).status).toBe(401);
    expect(sessionStore().read(id)).toBeUndefined();
  });

  it("does not bring the session back from the other container of a rolling update", async () => {
    const id = await withExpiredToken(false);
    const { open, grantedOnce } = heldRefresh();
    const other = openSessionStore(join(dir, "sessions.db"));
    try {
      const refresh = freshSession(other.read(id)!, "api", { store: other, tokens: tokenEndpoint });
      await grantedOnce;
      expect((await leave(browser, 150)).status).toBe(200);
      open();
      expect(await refresh).toBe("ended");
      expect(other.read(id)).toBeUndefined();
      expect(sessionStore().read(id)).toBeUndefined();
    } finally {
      other.close();
    }
  });
});

describe("signing out while the store refuses the deletion", () => {
  const locked = () => {
    throw new Error("database is locked");
  };

  it("tries once more", async () => {
    const { id } = await signedIn();
    vi.spyOn(sessionStore(), "delete").mockImplementationOnce(locked);
    expect((await leave()).status).toBe(200);
    expect(sessionStore().read(id)).toBeUndefined();
  });

  // The session is not over: its former identifier still opens it once the store recovers, and a
  // refresh may still write it. So it is a failure, and ending the sessions at the host ends it.
  it("is a failure when it refuses twice, never a success, the cookie cleared all the same", async () => {
    const { id } = await signedIn();
    vi.spyOn(sessionStore(), "delete").mockImplementationOnce(locked).mockImplementationOnce(locked);
    onSignOut(unreachable);
    const response = await leave();
    expect(response.status).toBe(503);
    expect(await response.clone().json()).toEqual({ identityHost: "unconfirmed" });
    expect(browser.cookies.size).toBe(0);
    expect(log.mock.calls.flat().join("\n")).toContain("Sign-out: the session could not be deleted.");
    await expectNoToken(response);

    const former = createBrowser(host);
    former.cookies.set(SESSION, id);
    const { data } = sessionStore().read(id)!;
    sessionStore().update(id, { ...data, api: { ...data.api!, expiresAt: Date.now() } });
    expect((await former.visit(forwarded, "/bff/api/workspaces")).status).toBe(200);

    await browser.signIn();
    expect((await endOthers()).status).toBe(204);
    const kept = sessionStore().read(id)!.data;
    sessionStore().update(id, { ...kept, api: { ...kept.api!, expiresAt: Date.now() } });
    expect((await former.visit(forwarded, "/bff/api/workspaces")).status).toBe(401);
    expect(sessionStore().read(id)).toBeUndefined();
  });

  it("is a failure when the store cannot be opened, the cookie cleared all the same", async () => {
    await signedIn();
    closeSessionStore();
    vi.stubEnv("SESSION_DATABASE_PATH", dir);
    const response = await leave();
    expect(response.status).toBe(503);
    expect(await response.clone().json()).toEqual({ identityHost: "unconfirmed" });
    expect(browser.cookies.size).toBe(0);
  });
});

it("BP002_AC_61_ending_every_other_session_from_the_web_leaves_the_other_device_signed_out", async () => {
  const lost = createBrowser(host);
  const { id, data } = await signedIn(lost);
  expect((await lost.visit(forwarded, "/bff/api/workspaces")).status).toBe(200);
  await browser.signIn();

  expect((await endOthers()).status).toBe(204);

  // Nothing it sends is accepted, and its next refresh is refused.
  expect((await lost.visit(forwarded, "/bff/api/workspaces")).status).toBe(401);
  expect(await tokenEndpoint().refresh(data.refreshToken!)).toEqual({ failure: "refused" });
  expect((await means(lost)).status).toBe(401);
  expect(sessionStore().read(id)).toBeUndefined();
  // The device that asked stays signed in.
  expect((await means()).status).toBe(200);
  expect((await browser.visit(forwarded, "/bff/api/workspaces")).status).toBe(200);
});

it("ending every other session is refused without the CSRF header, and ends nothing", async () => {
  const other = createBrowser(host);
  await other.signIn();
  await browser.signIn();
  const request = new NextRequest(`${WEB}/bff/identity/me/sessions/others`, { method: "DELETE", headers: { cookie: `${SESSION}=${browser.cookies.get(SESSION)}` } });
  expect((await forwardedDelete(request)).status).toBe(403);
  expect(host.sessionsEnded()).toBe(0);
});
