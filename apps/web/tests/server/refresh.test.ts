import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

import { NextRequest } from "next/server";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { CLIENT_ADDRESS_HEADER, clientAddressProof } from "../../src/server/bff/client-address-proof";
import { forward } from "../../src/server/bff/forward";
import { freshSession, LEASE_MS, type RefreshOutcome } from "../../src/server/bff/refresh";
import { createTokenEndpoint } from "../../src/server/bff/token-endpoint";
import { createServerClients } from "../../src/server/clients";
import { openSessionStore, type Session, type SessionStore } from "../../src/server/session/store";
import { fakeHost, IDENTITY, KEYS, REDIRECT_URI, WEB } from "../support/sign-in";

// The refreshes of a BFF session (ADR-ARCH-059 decisions 6 and 14, ADR-ARCH-064): one at a time per
// session, across the two containers of a rolling update too, `scope=identity` for the identity
// host, and only a refused refresh ends the session.

const config = { webBaseUrl: WEB, redirectUri: REDIRECT_URI, identityBaseUrl: IDENTITY, privateKey: KEYS.privateKey };

let dir: string;
let clock: number;
let stores: SessionStore[];
let host: ReturnType<typeof fakeHost>;
const now = () => clock;

beforeEach(() => {
  dir = mkdtempSync(join(tmpdir(), "bff-refresh-"));
  clock = 1_700_000_000_000;
  stores = [];
  host = fakeHost({ now });
  vi.spyOn(console, "error").mockImplementation(() => {});
});

afterEach(() => {
  vi.restoreAllMocks();
  for (const store of stores) store.close();
  rmSync(dir, { recursive: true, force: true });
});

/** A server process: its own store on the shared file. */
function container() {
  const store = openSessionStore(join(dir, "sessions.db"), { now });
  stores.push(store);
  const tokens = createTokenEndpoint(config, { fetch: host.asFetch(), now });
  return {
    store,
    fresh: (session: Session, target: "api" | "identity") => freshSession(session, target, { store, tokens: () => tokens, now }),
  };
}

/** Signs in at the fake host, by its own endpoints, and stores the session with an API token expired. */
async function signedIn(store: SessionStore): Promise<Session> {
  const url = new URL(`${IDENTITY}/connect/authorize`);
  const { createHash } = await import("node:crypto");
  const verifier = "v".repeat(43);
  url.search = new URLSearchParams({
    response_type: "code",
    client_id: "saasbtp-web",
    redirect_uri: REDIRECT_URI,
    scope: "offline_access api identity",
    state: "s".repeat(43),
    code_challenge: createHash("sha256").update(verifier).digest("base64url"),
    code_challenge_method: "S256",
  }).toString();
  const { headers } = await host.handle({ method: "GET", url: url.href, headers: new Headers(), body: "" });
  const code = new URL(headers.location).searchParams.get("code")!;
  const grant = await createTokenEndpoint(config, { fetch: host.asFetch(), now }).exchange(code, verifier);
  if ("failure" in grant) throw new Error("the exchange failed");
  host.tokenRequests.length = 0;
  return store.create({ api: { ...grant.accessToken, expiresAt: clock }, refreshToken: grant.refreshToken });
}

function session(outcome: RefreshOutcome): Session {
  if (typeof outcome === "string") throw new Error(`expected a session, got ${outcome}`);
  return outcome.session;
}

/** A gate: a token request stays in flight until it is opened. */
function gate() {
  let open!: () => void;
  const opened = new Promise<void>((resolve) => (open = resolve));
  return { open, opened };
}

const pause = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

async function accepted(path: string, token: string | undefined): Promise<number> {
  const headers = new Headers({ authorization: `Bearer ${token}`, [CLIENT_ADDRESS_HEADER]: clientAddressProof(config, "198.51.100.23", token ?? "", now()) });
  return (await host.handle({ method: "GET", url: path, headers, body: "" })).status;
}

describe("a refresh", () => {
  it("is not made while the target's token has more than 30 s left", async () => {
    const { store, fresh } = container();
    const created = store.create({ api: { value: "a", expiresAt: clock + 30_001 }, refreshToken: "r" });
    expect(session(await fresh(created, "api")).data.api?.value).toBe("a");
    expect(host.tokenRequests).toEqual([]);
  });

  it("with scope=identity gives a token the identity host accepts, which refuses the API's", async () => {
    const { store, fresh } = container();
    const created = await signedIn(store);
    const refreshed = session(await fresh(created, "identity"));
    expect(host.tokenRequests).toEqual([{ grant: "refresh_token", scope: "identity", status: 200 }]);
    expect(await accepted("/api/v1/me/means", refreshed.data.identity?.value)).toBe(200);
    expect(await accepted("/api/v1/me/means", refreshed.data.api?.value)).toBe(401);
    expect(store.read(created.id)?.data).toEqual(refreshed.data);
    // Kept until it expires: no second refresh.
    await fresh(refreshed, "identity");
    expect(host.tokenRequests).toHaveLength(1);
  });

  it("without a scope gives a token the API accepts, and keeps the identity token", async () => {
    const { store, fresh } = container();
    const withIdentity = session(await fresh(await signedIn(store), "identity"));
    const refreshed = session(await fresh(withIdentity, "api"));
    expect(host.tokenRequests.map((r) => r.scope)).toEqual(["identity", null]);
    expect(await accepted("/api/v1/workspaces", refreshed.data.api?.value)).toBe(200);
    expect(refreshed.data.identity).toEqual(withIdentity.data.identity);
  });

  it("is not possible without a refresh token: the person signs in again", async () => {
    const { store, fresh } = container();
    expect(await fresh(store.create({ api: { value: "a", expiresAt: clock } }), "api")).toBe("ended");
  });
});

describe("two refreshes of one session asked at once", () => {
  const slow = async (proceed: () => unknown) => {
    await pause(80);
    return proceed();
  };

  it.each([["in one container"], ["in the two containers of a rolling update"]])("are made one after the other, %s", async (where) => {
    const first = container();
    const second = where === "in one container" ? first : container();
    const created = await signedIn(first.store);
    host.intercept(slow);
    host.intercept(slow);
    const outcomes = await Promise.all([first.fresh(created, "api"), second.fresh(created, "identity")]);
    expect(host.tokenRequests.map((r) => r.status)).toEqual([200, 200]);
    expect(host.maxInFlight()).toBe(1);
    expect(host.sessionsEnded()).toBe(0);
    for (const outcome of outcomes) session(outcome);
    const stored = first.store.read(created.id)!.data;
    expect(await accepted("/api/v1/workspaces", stored.api?.value)).toBe(200);
    expect(await accepted("/api/v1/me/means", stored.identity?.value)).toBe(200);
  });

  it("for the same target make one request, whose token both use", async () => {
    const { store, fresh } = container();
    const created = await signedIn(store);
    host.intercept(slow);
    const [a, b] = await Promise.all([fresh(created, "identity"), fresh(created, "identity")]);
    expect(session(a).data.identity).toEqual(session(b).data.identity);
    expect(host.tokenRequests).toHaveLength(1);
  });
});

describe("a refresh that fails", () => {
  it("ends the BFF's session when the identity host refuses it", async () => {
    const { store, fresh } = container();
    const created = await signedIn(store);
    host.endSessions();
    expect(await fresh(created, "api")).toBe("ended");
    expect(store.read(created.id)).toBeUndefined();
  });

  it.each([
    ["the client assertion refused", { status: 401, body: '{"error":"invalid_client"}' }],
    ["an assertion for another audience", { status: 400, body: '{"error":"invalid_grant","error_uri":"https://documentation.openiddict.com/errors/ID2094"}' }],
    ["a server error", { status: 503, body: "" }],
    ["a redirect", { status: 307, body: "" }],
  ])("keeps the session on %s, and the next refresh succeeds", async (_, { status, body }) => {
    const { store, fresh } = container();
    const created = await signedIn(store);
    host.intercept(() => ({ status, headers: { location: "https://elsewhere.example.test/" }, body }));
    expect(await fresh(created, "api")).toBe("unavailable");
    expect(store.read(created.id)?.data).toEqual(created.data);
    expect(await accepted("/api/v1/workspaces", session(await fresh(created, "api")).data.api?.value)).toBe(200);
  });

  it.each([
    [
      "is lost",
      () => {
        throw new TypeError("fetch failed");
      },
    ],
    ["is a gateway's 504", () => ({ status: 504, headers: {}, body: "" })],
    ["is cut short", () => ({ status: 200, headers: {}, body: '{"access_token":"a' })],
  ])("is sent once more, at once, when its answer %s: the rotation it made does not end the session", async (_, lose) => {
    host = fakeHost({ now, leewayMs: 30_000 });
    const { store, fresh } = container();
    const created = await signedIn(store);
    host.intercept((proceed: () => unknown) => {
      proceed();
      return lose();
    });
    const refreshed = session(await fresh(created, "api"));
    expect(host.tokenRequests.map((r) => r.status)).toEqual([200, 200]);
    expect(await accepted("/api/v1/workspaces", refreshed.data.api?.value)).toBe(200);
  });

  it("keeps the session when both answers are lost", async () => {
    const { store, fresh } = container();
    const created = await signedIn(store);
    const lost = () => {
      throw new TypeError("fetch failed");
    };
    host.intercept(lost);
    host.intercept(lost);
    expect(await fresh(created, "api")).toBe("unavailable");
    expect(store.read(created.id)).toBeDefined();
    session(await fresh(created, "api"));
  });

  it("leaves a token that has not expired in use, though it is close to it", async () => {
    const { store, fresh } = container();
    const { data } = await signedIn(store);
    const closing = store.create({ ...data, api: { value: "still-valid", expiresAt: clock + 10_000 } });
    host.intercept(() => ({ status: 503, headers: {}, body: "" }));
    expect(session(await fresh(closing, "api")).data.api?.value).toBe("still-valid");
    const unset = () => {
      throw new Error("a setting is missing");
    };
    expect(session(await freshSession(closing, "api", { store, tokens: unset, now })).data.api?.value).toBe("still-valid");
    clock += 10_000;
    await expect(freshSession(closing, "api", { store, tokens: unset, now })).rejects.toThrow("a setting is missing");
  });

  // The refresh made ahead of the expiry is refused: the token has 10 s left, and must not serve.
  describe("because it is refused, the token still valid,", () => {
    const locked = () => {
      throw new Error("database is locked");
    };

    async function refusedAhead() {
      const { store, fresh } = container();
      const { data } = await signedIn(store);
      const closing = store.create({ ...data, api: { value: "still-valid", expiresAt: clock + 10_000 } });
      host.endSessions();
      const upstream = vi.fn(async () => Response.json({}));
      const ask = () =>
        forward(new NextRequest(`${WEB}/bff/api/workspaces`), {
          clients: createServerClients({ apiBaseUrl: "https://api.example.test", identityBaseUrl: IDENTITY }, upstream as unknown as typeof fetch),
          readSession: () => store.read(closing.id) ?? undefined,
          freshSession: fresh,
          browserAddress: () => undefined,
          proveAddress: () => "",
        });
      return { store, closing, upstream, ask };
    }

    it("ends the session when the store refuses the first deletion only", async () => {
      const { store, closing, upstream, ask } = await refusedAhead();
      const deletion = vi.spyOn(store, "deleteHeld").mockImplementationOnce(locked);
      expect((await ask()).status).toBe(401);
      expect(deletion).toHaveBeenCalledTimes(2);
      expect(store.read(closing.id)).toBeUndefined();
      expect(upstream).not.toHaveBeenCalled();
    });

    it("forwards nothing when the session cannot be deleted, and the next request ends it", async () => {
      const { store, closing, upstream, ask } = await refusedAhead();
      vi.spyOn(store, "deleteHeld").mockImplementationOnce(locked).mockImplementationOnce(locked);
      expect((await ask()).status).toBe(503);
      expect((await ask()).status).toBe(401);
      expect(store.read(closing.id)).toBeUndefined();
      expect(upstream).not.toHaveBeenCalled();
    });

    it("forwards nothing when another holder has taken the lease over and has no newer token yet", async () => {
      const { store, closing, upstream, ask } = await refusedAhead();
      vi.spyOn(store, "deleteHeld").mockReturnValueOnce(false);
      expect((await ask()).status).toBe(503);
      expect(store.read(closing.id)).toBeDefined();
      expect(upstream).not.toHaveBeenCalled();
    });
  });

  it("writes the tokens once more when the store refuses the first write", async () => {
    const { store, fresh } = container();
    const created = await signedIn(store);
    const write = vi.spyOn(store, "completeRefresh").mockImplementationOnce(() => {
      throw new Error("database is locked");
    });
    const refreshed = session(await fresh(created, "api"));
    expect(write).toHaveBeenCalledTimes(2);
    expect(store.read(created.id)?.data).toEqual(refreshed.data);
  });
});

// A process suspended while it refreshes: its lease expires, another container refreshes the
// session, then the first one resumes.
describe("a holder whose lease was taken over", () => {
  type Late = (proceed: () => unknown) => unknown;
  const answers: [string, Late][] = [
    ["succeeds", () => ({ status: 200, headers: {}, body: JSON.stringify({ access_token: "stale", token_type: "Bearer", expires_in: 600, refresh_token: "stale-r" }) })],
    ["is refused", () => ({ status: 400, headers: {}, body: '{"error":"invalid_grant"}' })],
    ["fails", () => ({ status: 503, headers: {}, body: "" })],
    [
      "is lost",
      () => {
        throw new TypeError("fetch failed");
      },
    ],
  ];

  it.each(answers)("changes nothing when its refresh %s late, and sends no other", async (_, late) => {
    const first = container();
    const second = container();
    const created = await signedIn(first.store);
    const { open, opened } = gate();
    host.intercept(async (proceed: () => unknown) => {
      await opened;
      return late(proceed);
    });
    const suspended = first.fresh(created, "api");
    clock += LEASE_MS;
    const newer = session(await second.fresh(created, "api"));
    open();
    // It serves what the other container stored.
    expect(session(await suspended).data).toEqual(newer.data);
    expect(second.store.read(created.id)?.data).toEqual(newer.data);
    expect(host.tokenRequests).toHaveLength(1);
    expect(host.sessionsEnded()).toBe(0);
  });

  it("sends no retry past its lease, even when nobody took it over", async () => {
    const { store, fresh } = container();
    const created = await signedIn(store);
    host.intercept((proceed: () => unknown) => {
      proceed();
      clock += LEASE_MS;
      throw new TypeError("fetch failed");
    });
    expect(await fresh(created, "api")).toBe("unavailable");
    expect(host.tokenRequests).toHaveLength(1);
    expect(host.sessionsEnded()).toBe(0);
    expect(store.read(created.id)).toBeDefined();
  });

  it("leaves a lease shorter than the identity host's 30 s leeway", () => {
    expect(LEASE_MS).toBeLessThan(30_000);
  });
});

it("gives up, the session kept, when another holder keeps the lease", async () => {
  const { store } = container();
  const created = await signedIn(store);
  expect(store.acquireLease(created.id, "another", LEASE_MS)).toBe(true);
  const tokens = createTokenEndpoint(config, { fetch: host.asFetch(), now });
  const outcome = await freshSession(created, "api", { store, tokens: () => tokens, now, waitMs: 120 });
  expect(outcome).toBe("unavailable");
  expect(host.tokenRequests).toEqual([]);
  expect(store.read(created.id)).toBeDefined();
});
