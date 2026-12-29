import { createHash } from "node:crypto";
import { once } from "node:events";
import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { Worker } from "node:worker_threads";

import { NextRequest } from "next/server";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { GET as authorRoute } from "../../src/app/bff/founding/author/route";
import { GET as readingRoute } from "../../src/app/bff/founding/[reference]/route";
import { POST as openingRoute } from "../../src/app/bff/founding/opening/route";
import { POST as foundingRoute } from "../../src/app/bff/founding/route";
import { found, foundingAuthor, inTime } from "../../src/server/bff/founding";
import { openFounding, readFounding } from "../../src/server/bff/founding-opening";
import { freshSession, LEASE_MS, refreshForFounding } from "../../src/server/bff/refresh";
import { createTokenEndpoint } from "../../src/server/bff/token-endpoint";
import { createServerClients } from "../../src/server/clients";
import { ServerConfigError } from "../../src/server/config";
import { closeSessionStore } from "../../src/server/session";
import { BUSY_TIMEOUT_MS, openSessionStore, type Session, type SessionStore } from "../../src/server/session/store";
import { createBrowser } from "../support/browser";
import { PROXY } from "../support/connection";
import { createFakeFoundingReferences } from "../support/fake-founding-references.mjs";
import { accountOf, createFakeIdentityHost } from "../support/fake-identity-host.mjs";
import { API, fakeHost, IDENTITY, KEYS, REDIRECT_URI, WEB } from "../support/sign-in";

// The founding's routes (BP-001 contract.md §6 and §7, ADR-ARCH-090 points 2 and 6): sent for its author
// only, with the token of this request's own refresh, within bounds measured on a monotonic clock that the
// tests control. The API is a stub that accepts what the fake identity host issued.

const config = { webBaseUrl: WEB, redirectUri: REDIRECT_URI, identityBaseUrl: IDENTITY, privateKey: KEYS.privateKey };
const REFERENCE = "01890a5d-ac96-774b-bcce-b302099a8057";
const NAMES = { organizationName: "Entreprise de test", workspaceName: "Chantier Nord" };
const UUID_V7 = /^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

type Sent = { url: string; token: string; body: Record<string, unknown>; init: RequestInit };

let dir: string;
let clock: number;
let monotonic: number;
/** When Node.js received the request, when that is before the handler starts. */
let arrival: number | undefined;
let person: string;
let host: ReturnType<typeof createFakeIdentityHost>;
let stores: SessionStore[];
let sent: Sent[];
/** What the API answers a token it accepts. */
let api: (call: Sent, person: string) => Response | Promise<Response>;
/** The references the API gave each person, and their companies. */
let references: ReturnType<typeof createFakeFoundingReferences>;
let log: ReturnType<typeof vi.spyOn>;
const now = () => clock;

/** Time passes, on both clocks. */
function pass(ms: number) {
  clock += ms;
  monotonic += ms;
}

beforeEach(() => {
  dir = mkdtempSync(join(tmpdir(), "bff-founding-"));
  clock = 1_700_000_000_000;
  monotonic = 5_000_000;
  arrival = undefined;
  person = "amina";
  stores = [];
  sent = [];
  host = createFakeIdentityHost({ origin: IDENTITY, publicKey: KEYS.publicPem, redirectUri: REDIRECT_URI, now, leewayMs: 30_000, person: () => person });
  references = createFakeFoundingReferences();
  api = ({ body }) => Response.json({ id: body.organizationId, name: body.organizationName, status: "declared" }, { status: 201 });
  log = vi.spyOn(console, "error").mockImplementation(() => {});
});

afterEach(() => {
  vi.restoreAllMocks();
  for (const store of stores) store.close();
  rmSync(dir, { recursive: true, force: true });
});

const callApi = async (input: RequestInfo | URL, init: RequestInit = {}) => {
  const headers = new Headers(init.headers);
  const call = { url: String(input), token: headers.get("authorization")!.replace("Bearer ", ""), body: init.body === undefined ? {} : JSON.parse(String(init.body)), init };
  sent.push(call);
  const caller = host.apiCaller(headers);
  return caller === undefined ? new Response(null, { status: 401 }) : api(call, caller);
};

/** The API's two operations of the opening and the read, as its contract has them. */
const operations = ({ url, body, init }: Sent, caller: string): Response => {
  const { status, body: answered } =
    init.method === "POST" ? references.give(caller, body as { proposedId: string }) : references.read(caller, url.split("/").at(-1)!);
  return answered === undefined ? new Response(null, { status }) : Response.json(answered, { status });
};

/** A server process: its own store on the shared file. */
function container() {
  const store = openSessionStore(join(dir, "sessions.db"), { now });
  stores.push(store);
  const tokens = createTokenEndpoint(config, { fetch: host.asFetch(), now });
  const deps = {
    clients: createServerClients({ apiBaseUrl: API, identityBaseUrl: IDENTITY }, callApi as typeof fetch),
    store: (() => store) as (waitMs?: () => number) => SessionStore,
    sessionId: (request: NextRequest) => request.headers.get("x-test-session") ?? undefined,
    tokens: () => tokens,
    monotonic: () => monotonic,
    arrivedAt: (): number | undefined => arrival ?? monotonic,
  };
  const ordinaryDeps = { ...deps, freshSession: (session: Session) => freshSession(session, "api", { store, tokens: () => tokens, now }) };
  const headers = (session?: Session): Record<string, string> => (session ? { "x-test-session": session.id } : {});
  const author = (session?: Session) => foundingAuthor(new NextRequest(`${WEB}/bff/founding/author`, { headers: headers(session) }), deps);
  return {
    store,
    deps,
    author,
    authorOf: async (session: Session) => ((await author(session).json()) as { author: string }).author,
    post: (session: Session | undefined, body: unknown, changed: Partial<typeof deps> = {}) =>
      found(
        new NextRequest(`${WEB}/bff/founding`, {
          method: "POST",
          headers: { "X-CSRF": "1", "content-type": "application/json", ...headers(session) },
          body: typeof body === "string" ? body : JSON.stringify(body),
        }),
        { ...deps, ...changed },
      ),
    async found(session: Session, changed: Partial<typeof deps> = {}) {
      return this.post(session, { author: await this.authorOf(session), organizationId: REFERENCE, ...NAMES }, changed);
    },
    /** An opening for the session's own author, unless the body says otherwise. */
    async open(session: Session, body: object = {}) {
      return this.openWith(session, { author: await this.authorOf(session), shown: [], ...body });
    },
    openWith: (session: Session | undefined, body: unknown) =>
      openFounding(
        new NextRequest(`${WEB}/bff/founding/opening`, {
          method: "POST",
          headers: { "X-CSRF": "1", "content-type": "application/json", ...headers(session) },
          body: typeof body === "string" ? body : JSON.stringify(body),
        }),
        ordinaryDeps,
      ),
    async read(session: Session, reference: string, author?: string) {
      return this.readWith(session, reference, `?${new URLSearchParams({ author: author ?? (await this.authorOf(session)) })}`);
    },
    readWith: (session: Session | undefined, reference: string, search: string) =>
      readFounding(new NextRequest(`${WEB}/bff/founding/${encodeURIComponent(reference)}${search}`, { headers: headers(session) }), reference, ordinaryDeps),
    ordinary: (session: Session, target: "api" | "identity") => freshSession(session, target, { store, tokens: () => tokens, now }),
  };
}

/** Signs `who` in at the fake host. The session's API token is valid for 10 minutes. */
async function signedIn(store: SessionStore, who = "amina"): Promise<Session> {
  person = who;
  const verifier = "v".repeat(43);
  const url = new URL(`${IDENTITY}/connect/authorize`);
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
  const grant = await createTokenEndpoint(config, { fetch: host.asFetch(), now }).exchange(new URL(headers.location).searchParams.get("code")!, verifier);
  if ("failure" in grant) throw new Error("the exchange failed");
  host.tokenRequests.length = 0;
  return store.create({ api: grant.accessToken, refreshToken: grant.refreshToken });
}

const logged = () => log.mock.calls.flat().map(String).join("\n");

/** Neither a token the host issued, nor the account's identifier, is in the answer or the log. */
async function expectNothingRevealed(response: Response, issued = 3) {
  const text = [[...response.headers].join("\n"), await response.clone().text(), logged()].join("\n");
  expect(host.issued.length).toBeGreaterThanOrEqual(issued);
  for (const secret of [...host.issued, accountOf("amina"), accountOf("moussa")]) expect(text).not.toContain(secret);
}

async function expectNotSent(response: Response, status = 503) {
  expect(response.status).toBe(status);
  expect(await response.clone().text()).toBe("");
  expect(sent).toEqual([]);
  await expectNothingRevealed(response);
}

type Late = (proceed: () => unknown) => unknown;
const lost: Late = (proceed) => {
  proceed();
  throw new TypeError("fetch failed");
};

describe("BP001_AC_10: the token of a founding", () => {
  it("is the one this request's own refresh obtained, though the session holds a valid one", async () => {
    const web = container();
    const { store } = web;
    const session = await signedIn(store);
    const response = await web.found(session);
    expect(response.status).toBe(201);
    expect(response.headers.get("cache-control")).toBe("no-store");
    expect(await response.clone().json()).toEqual({ id: REFERENCE, name: NAMES.organizationName, status: "declared" });
    expect(host.tokenRequests).toEqual([{ grant: "refresh_token", scope: null, status: 200 }]);
    expect(sent).toHaveLength(1);
    expect(sent[0].url).toBe(`${API}/api/v1/organizations`);
    expect(sent[0].token).not.toBe(session.data.api!.value);
    expect(sent[0].token).toBe(store.read(session.id)!.data.api!.value);
    expect(sent[0].init).toMatchObject({ method: "POST", redirect: "error" });
    await expectNothingRevealed(response);
  });

  it("is refreshed again at each sending, with a new replacementId, and nothing else of the browser's", async () => {
    const web = container();
    const session = await signedIn(web.store);
    const author = await web.authorOf(session);
    const body = { author, organizationId: REFERENCE, ...NAMES, replacementId: "mine", founderId: "someone" };
    await web.post(session, body);
    await web.post(session, body);
    expect(new Set(sent.map((call) => call.token)).size).toBe(2);
    expect(new Set(sent.map((call) => call.body.replacementId)).size).toBe(2);
    for (const call of sent) {
      expect(call.body).toEqual({ organizationId: REFERENCE, ...NAMES, replacementId: expect.stringMatching(UUID_V7) });
    }
  });

  it("is the second refresh's when the first answer is lost", async () => {
    const web = container();
    const session = await signedIn(web.store);
    host.intercept(lost);
    const response = await web.found(session);
    expect(response.status).toBe(201);
    expect(host.tokenRequests.map((request) => request.status)).toEqual([200, 200]);
    // The third and last pair the host issued: the sign-in's, the lost one's, this one's.
    expect(sent.map((call) => call.token)).toEqual([host.issued.at(-2)]);
  });

  // The request's own limit hides this at the route: no request is young enough to be sent past 30 s.
  it("has its age counted from the sending of the refresh that was answered, not of the lost one", async () => {
    const web = container();
    const session = await signedIn(web.store);
    host.intercept((proceed: () => unknown) => {
      pass(8000);
      return lost(proceed);
    });
    host.intercept((proceed: () => unknown) => {
      pass(3000);
      return proceed();
    });
    const refreshed = await refreshForFounding(session, { store: web.store, tokens: web.deps.tokens, monotonic: () => monotonic, stillWanted: () => true, storeWaitMs: () => BUSY_TIMEOUT_MS });
    expect(refreshed).toMatchObject({ askedAt: 5_008_000, session: { data: { api: { value: host.issued.at(-2) } } } });
    expect(monotonic).toBe(5_011_000);
  });

  describe("and its two limits, one apart from the other:", () => {
    it.each([
      [30_000, true],
      [30_001, false],
    ])("%i ms after its refresh was asked, sent: %s", (age, expected) => {
      expect(inTime(1000 + age, { arrivedAt: 1000 + age, askedAt: 1000 })).toBe(expected);
    });
    it.each([
      [20_999, true],
      [21_000, false],
    ])("%i ms after the request arrived, sent: %s", (age, expected) => {
      expect(inTime(1000 + age, { arrivedAt: 1000, askedAt: 1000 + age })).toBe(expected);
    });
  });

  /** The process pauses once the tokens are written. */
  function pauseAfterWrite(store: SessionStore, ms: number) {
    const write = store.completeLiveRefresh;
    vi.spyOn(store, "completeLiveRefresh").mockImplementation((...args) => {
      const written = write(...args);
      pass(ms);
      return written;
    });
  }

  it("is sent after a pause that ends just before 21 s", async () => {
    const web = container();
    const session = await signedIn(web.store);
    pauseAfterWrite(web.store, 20_999);
    expect((await web.found(session)).status).toBe(201);
    expect(sent).toHaveLength(1);
  });

  it.each([21_000, 30_001])("is not sent after a pause of %i ms once written", async (ms) => {
    const web = container();
    const session = await signedIn(web.store);
    pauseAfterWrite(web.store, ms);
    await expectNotSent(await web.found(session));
    expect(host.tokenRequests).toHaveLength(1);
    expect(logged()).toContain("Founding not sent: too much time has passed.");
  });

  it("is not sent 21 s after the request arrived, though the token has just been asked for", async () => {
    const web = container();
    const session = await signedIn(web.store);
    host.intercept((proceed: () => unknown) => {
      pass(20_990);
      return lost(proceed);
    });
    host.intercept((proceed: () => unknown) => {
      pass(10);
      return proceed();
    });
    await expectNotSent(await web.found(session));
    // The second refresh was answered 10 ms after it was sent.
    expect(host.tokenRequests).toHaveLength(2);
  });

  it.each([
    [20_999, 201, 1],
    [21_000, 503, 0],
  ])("counts the time before the handler started: %i ms of it give %i", async (before, status, calls) => {
    const web = container();
    const session = await signedIn(web.store);
    arrival = monotonic - before;
    expect((await web.found(session)).status).toBe(status);
    expect(sent).toHaveLength(calls);
  });

  it("is not sent when the arrival is not known", async () => {
    const web = container();
    const session = await signedIn(web.store);
    await expectNotSent(await web.found(session, { arrivedAt: () => undefined }));
    expect(host.tokenRequests).toEqual([]);
  });

  it("is not asked for again when the first answer is lost once 21 s are over, the lease still held", async () => {
    const web = container();
    const session = await signedIn(web.store);
    arrival = monotonic - 20_000;
    host.intercept((proceed: () => unknown) => {
      pass(8000);
      return lost(proceed);
    });
    await expectNotSent(await web.found(session));
    expect(host.tokenRequests).toHaveLength(1);
  });

  it("is not even refreshed for a request that is already 21 s old", async () => {
    const web = container();
    const session = await signedIn(web.store);
    const read = web.store.read;
    vi.spyOn(web.store, "read").mockImplementation((id) => {
      monotonic += 21_000;
      return read(id);
    });
    await expectNotSent(await web.found(session));
    expect(host.tokenRequests).toEqual([]);
  });
});

describe("BP001_AC_10: a founding's route ends within 31 s of the request's arrival", () => {
  const REFUSED = { status: 400, headers: {}, body: '{"error":"invalid_grant"}' };
  const elapsed = () => monotonic - arrival!;

  /** The refresh is sent just before 21 s and answered 8 s later. */
  function answeredAt28900(answer: (proceed: () => unknown) => unknown = (proceed) => proceed()) {
    arrival = monotonic - 20_900;
    host.intercept((proceed: () => unknown) => {
      pass(8000);
      return answer(proceed);
    });
  }

  /** The other container holds the lock: each call of `method` uses the whole of the wait it is given, then throws. */
  function locked(store: SessionStore, method: "completeLiveRefresh" | "deleteHeld" | "releaseLease") {
    const waits: (number | undefined)[] = [];
    vi.spyOn(store, method).mockImplementation((...args: unknown[]) => {
      const wait = args[method === "completeLiveRefresh" ? 3 : 2] as number | undefined;
      waits.push(wait);
      pass(Math.min(wait ?? BUSY_TIMEOUT_MS, BUSY_TIMEOUT_MS));
      throw new Error("database is locked");
    });
    return waits;
  }

  it("the write of the tokens reads the clock once, under the lock", async () => {
    let reads = 0;
    // Each reading of the clock is a second after the last: a second one would find the lease over.
    const store = openSessionStore(join(dir, "clock.db"), { now: () => clock + 1000 * reads++ });
    stores.push(store);
    const { id } = store.create({ refreshToken: "old" });
    store.acquireLease(id, "a", 1500);
    const before = reads;
    expect(store.completeLiveRefresh(id, "a", { refreshToken: "new" })).toBe(true);
    expect(reads - before).toBe(1);
  });

  it("tokens answered 28.9 s after the arrival are written, and nothing is sent", async () => {
    const web = container();
    const session = await signedIn(web.store);
    const write = vi.spyOn(web.store, "completeLiveRefresh");
    answeredAt28900();
    await expectNotSent(await web.found(session));
    expect(elapsed()).toBe(28_900);
    expect(write.mock.calls.map((call) => call[3])).toEqual([BUSY_TIMEOUT_MS]);
    expect(web.store.read(session.id)!.data).toMatchObject({ api: { value: host.issued.at(-2) }, refreshToken: host.issued.at(-1) });
  });

  it("their write, tried twice, then the release wait for the lock only for what is left", async () => {
    const web = container();
    const session = await signedIn(web.store);
    const writes = locked(web.store, "completeLiveRefresh");
    const releases = locked(web.store, "releaseLease");
    answeredAt28900();
    await expectNotSent(await web.found(session));
    expect(writes).toEqual([BUSY_TIMEOUT_MS, 100]);
    expect(releases).toEqual([0]);
    expect(elapsed()).toBe(31_000);
  });

  it("so does the deletion of a session whose refresh is refused then", async () => {
    const web = container();
    const session = await signedIn(web.store);
    const deletions = locked(web.store, "deleteHeld");
    const releases = locked(web.store, "releaseLease");
    answeredAt28900(() => REFUSED);
    await expectNotSent(await web.found(session), 401);
    expect(deletions).toEqual([BUSY_TIMEOUT_MS, 100]);
    expect(releases).toEqual([0]);
    expect(elapsed()).toBe(31_000);
  });

  it("a lease that comes too late starts no refresh, and is given back within what is left", async () => {
    const web = container();
    const session = await signedIn(web.store);
    const acquire = web.store.acquireLease;
    vi.spyOn(web.store, "acquireLease").mockImplementation((...args) => {
      const obtained = acquire(...args);
      pass(4000);
      return obtained;
    });
    const releases = locked(web.store, "releaseLease");
    arrival = monotonic - 20_000;
    await expectNotSent(await web.found(session));
    expect(host.tokenRequests).toEqual([]);
    expect(releases).toEqual([BUSY_TIMEOUT_MS]);
    expect(elapsed()).toBeLessThanOrEqual(31_000);
  });

  it("the lease is not waited for past 21 s", async () => {
    const web = container();
    const session = await signedIn(web.store);
    const acquire = vi.spyOn(web.store, "acquireLease").mockImplementation(() => {
      pass(600);
      return false;
    });
    arrival = monotonic - 20_000;
    await expectNotSent(await web.found(session));
    expect(acquire).toHaveBeenCalledTimes(2);
  });

  it("no refresh begins once the read made under the lease has ended past 21 s", async () => {
    const web = container();
    const session = await signedIn(web.store);
    const read = web.store.read;
    const reads = vi.spyOn(web.store, "read").mockImplementation((...args) => {
      if (reads.mock.calls.length === 2) pass(1000);
      return read(...args);
    });
    const author = createHash("sha256").update(`saasbtp-web founding author v1\n${accountOf("amina")}`).digest("base64url");
    arrival = monotonic - 20_500;
    await expectNotSent(await web.post(session, { author, organizationId: REFERENCE, ...NAMES }));
    expect(reads).toHaveBeenCalledTimes(2);
    expect(host.tokenRequests).toEqual([]);
  });

  it.each([
    [0, 0, 2000],
    [29_000, 0, 2000],
    [29_001, 0, 1999],
    [30_500, 0, 500],
    [30_500, 300, 200],
    [40_000, 0, 0],
  ])("arrived %i ms ago, the store opened in %i ms, the first read may wait %i ms", async (before, opening, left) => {
    const web = container();
    const session = await signedIn(web.store);
    const author = await web.authorOf(session);
    const read = vi.spyOn(web.store, "read");
    const given: (number | undefined)[] = [];
    arrival = monotonic - before;
    await web.post(
      session,
      { author, organizationId: REFERENCE, ...NAMES },
      {
        store: (waitMs) => {
          given.push(waitMs?.());
          if (given.length === 1) pass(opening);
          return web.store;
        },
      },
    );
    expect(given[0]).toBe(Math.min(2000, Math.max(0, 31_000 - before)));
    expect(read.mock.calls[0][1]).toBe(left);
  });
});

describe("BP001_AC_10: the refreshes of one session", () => {
  const slow: Late = async (proceed) => {
    await new Promise((resolve) => setTimeout(resolve, 80));
    return proceed();
  };

  it.each([["one container"], ["the two containers of a rolling update"]])("of two foundings and an ordinary request are made one after the other, in %s", async (where) => {
    // As strict as can be: a refresh token used twice ends the session at once.
    host = createFakeIdentityHost({ origin: IDENTITY, publicKey: KEYS.publicPem, redirectUri: REDIRECT_URI, now, person: () => person });
    const first = container();
    const second = where === "one container" ? first : container();
    const session = await signedIn(first.store);
    for (let i = 0; i < 3; i++) host.intercept(slow);
    const [a, b, ordinary] = await Promise.all([first.found(session), second.found(session), second.ordinary(session, "identity")]);
    expect([a.status, b.status]).toEqual([201, 201]);
    expect(ordinary).toHaveProperty("session");
    expect(host.tokenRequests.map((request) => request.status)).toEqual([200, 200, 200]);
    expect(host.maxInFlight()).toBe(1);
    expect(host.sessionsEnded()).toBe(0);
    expect(new Set(sent.map((call) => call.token)).size).toBe(2);
    // The chain is whole: the next refresh is accepted.
    expect((await first.found(session)).status).toBe(201);
  });

  it("never use the token another request obtained while this one waited", async () => {
    const web = container();
    const session = await signedIn(web.store);
    web.store.acquireLease(session.id, "another", LEASE_MS);
    const waiting = web.found(session);
    await new Promise((resolve) => setTimeout(resolve, 60));
    expect(sent).toEqual([]);
    const { data } = web.store.read(session.id)!;
    web.store.completeRefresh(session.id, "another", { ...data, api: { value: "another-request's", expiresAt: clock + 600_000 } });
    expect((await waiting).status).toBe(201);
    expect(sent[0].token).toBe(host.issued.at(-2));
  });

  it.each([
    ["never comes", () => false],
    ["comes once they are over", undefined],
  ])("wait 5 s for the lease; when it %s, 503 and no refresh", async (_, lease) => {
    const web = container();
    const session = await signedIn(web.store);
    const acquire = web.store.acquireLease;
    let tries = 0;
    vi.spyOn(web.store, "acquireLease").mockImplementation((...args) => {
      tries += 1;
      // The store's own wait for the file's lock.
      if (tries === 1) pass(4999);
      else pass(1);
      return lease || tries === 1 ? false : acquire(...args);
    });
    await expectNotSent(await web.found(session));
    expect(tries).toBe(2);
    expect(host.tokenRequests).toEqual([]);
    expect(logged()).toContain("Founding not sent: the session's lease was not obtained in time.");
    // Given back at once.
    expect(acquire(session.id, "next", 1000)).toBe(true);
  });

  it("stop at 5 s: a try that would begin then is not made, each is given the time left, and nothing is released", async () => {
    const web = container();
    const session = await signedIn(web.store);
    const release = vi.spyOn(web.store, "releaseLease");
    const acquire = vi.spyOn(web.store, "acquireLease").mockImplementation(() => {
      if (acquire.mock.calls.length === 1) pass(4000);
      // The last millisecond passes while the founding sleeps.
      else {
        pass(999);
        setTimeout(() => pass(1), 0);
      }
      return false;
    });
    await expectNotSent(await web.found(session));
    expect(acquire.mock.calls.map((call) => call[3])).toEqual([BUSY_TIMEOUT_MS, 1000]);
    expect(release).not.toHaveBeenCalled();
  });

  it("are made for a lease that comes just before 5 s", async () => {
    const web = container();
    const session = await signedIn(web.store);
    const acquire = web.store.acquireLease;
    vi.spyOn(web.store, "acquireLease").mockImplementation((...args) => {
      pass(4900);
      return acquire(...args);
    });
    expect((await web.found(session)).status).toBe(201);
  });

  it("end with the session when the person signs out while a founding waits", async () => {
    const web = container();
    const session = await signedIn(web.store);
    web.store.acquireLease(session.id, "another", LEASE_MS);
    const acquire = web.store.acquireLease;
    const refused = new Promise<void>((resolve) => {
      vi.spyOn(web.store, "acquireLease").mockImplementation((...args) => {
        const obtained = acquire(...args);
        if (!obtained) resolve();
        return obtained;
      });
    });
    const waiting = web.found(session);
    await refused;
    web.store.delete(session.id);
    await expectNotSent(await waiting, 401);
    expect(host.tokenRequests).toEqual([]);
  });
});

describe("BP001_AC_10: a lease that is over when the refresh is answered", () => {
  it("because it expired, its holder still recorded: nothing sent, nothing written", async () => {
    const web = container();
    const session = await signedIn(web.store);
    host.intercept((proceed: () => unknown) => {
      clock += LEASE_MS;
      return proceed();
    });
    await expectNotSent(await web.found(session));
    expect(web.store.read(session.id)?.data).toEqual(session.data);
  });

  it("because another container took it over: nothing sent, and what that one wrote stays", async () => {
    const web = container();
    const other = container();
    const session = await signedIn(web.store);
    const theirs = { ...session.data, refreshToken: "theirs" };
    host.intercept((proceed: () => unknown) => {
      clock += LEASE_MS;
      expect(other.store.acquireLease(session.id, "other", LEASE_MS)).toBe(true);
      expect(other.store.update(session.id, theirs)).toBe(true);
      return proceed();
    });
    await expectNotSent(await web.found(session));
    expect(web.store.read(session.id)?.data).toEqual(theirs);
    expect(other.store.holdsLease(session.id, "other")).toBe(true);
  });

  it("because the write waited for the other container's lock until then: nothing sent, nothing written", async () => {
    const web = container();
    // What the two threads say to each other: the lock is released, the write has begun.
    const flags = new Int32Array(new SharedArrayBuffer(8));
    const released = () => Atomics.load(flags, 0) === 1;
    // The lease's time is over at the moment the lock is released.
    const store = openSessionStore(join(dir, "sessions.db"), { now: () => clock + (released() ? LEASE_MS : 0) });
    stores.push(store);
    const session = await signedIn(store);
    const complete = store.completeLiveRefresh;
    const write = vi.spyOn(store, "completeLiveRefresh").mockImplementation((...args) => {
      expect(released()).toBe(false);
      Atomics.store(flags, 1, 1);
      Atomics.notify(flags, 1);
      return complete(...args);
    });
    let exited!: Promise<unknown>;
    host.intercept(async (proceed: () => unknown) => {
      const holder = new Worker(fileURLToPath(new URL("../support/lock-holder.mjs", import.meta.url)), {
        workerData: { path: join(dir, "sessions.db"), holdMs: 200, flags },
      });
      exited = once(holder, "exit");
      await once(holder, "message");
      return proceed();
    });
    const response = await web.found(session, { store: () => store });
    expect(released()).toBe(true);
    expect(write.mock.results).toEqual([{ type: "return", value: false }]);
    await expectNotSent(response);
    expect(store.read(session.id)?.data).toEqual(session.data);
    await exited;
  });
});

describe("BP001_AC_10: a refresh that gives nothing to send", () => {
  it("because its tokens are not written: 503, nothing sent, written once more first", async () => {
    const web = container();
    const session = await signedIn(web.store);
    const write = vi.spyOn(web.store, "completeLiveRefresh").mockImplementation(() => {
      throw new Error("database is locked");
    });
    await expectNotSent(await web.found(session));
    expect(write).toHaveBeenCalledTimes(2);
    expect(web.store.read(session.id)?.data).toEqual(session.data);
  });

  it("because both answers are lost: 503, and the next founding takes the lease at once and is sent", async () => {
    const web = container();
    const session = await signedIn(web.store);
    host.intercept(lost);
    host.intercept(lost);
    await expectNotSent(await web.found(session));
    const acquired = vi.spyOn(web.store, "acquireLease");
    expect((await web.found(session)).status).toBe(201);
    expect(acquired).toHaveBeenCalledTimes(1);
  });

  it("because the identity host fails: 503, never the token still held, the session kept", async () => {
    const web = container();
    const session = await signedIn(web.store);
    host.intercept(() => ({ status: 503, headers: {}, body: "" }));
    await expectNotSent(await web.found(session));
    expect(web.store.read(session.id)?.data).toEqual(session.data);
  });

  it("because it is refused: 401, the session over, even when it cannot be deleted", async () => {
    const web = container();
    const session = await signedIn(web.store);
    host.endSessions();
    const remove = vi.spyOn(web.store, "deleteHeld").mockImplementation(() => {
      throw new Error("database is locked");
    });
    await expectNotSent(await web.found(session), 401);
    remove.mockRestore();
    await expectNotSent(await web.found(session), 401);
    expect(web.store.read(session.id)).toBeUndefined();
  });

  it.each([
    ["the session can be read", false],
    ["the session cannot be read", true],
  ])("because it is refused after another container took the lease over: 503, not the end of the session, whether or not %s", async (_, unreadable) => {
    const web = container();
    const other = container();
    const session = await signedIn(web.store);
    host.intercept(() => {
      clock += LEASE_MS;
      other.store.acquireLease(session.id, "other", LEASE_MS);
      if (unreadable) {
        vi.spyOn(web.store, "read").mockImplementation(() => {
          throw new Error("database is locked");
        });
      }
      return { status: 400, headers: {}, body: '{"error":"invalid_grant"}' };
    });
    await expectNotSent(await web.found(session));
    expect(other.store.read(session.id)?.data).toEqual(session.data);
  });

  it("because a setting is missing: 500, its name in the log", async () => {
    const web = container();
    const session = await signedIn(web.store);
    const tokens = () => {
      throw new ServerConfigError("WEB_BASE_URL must be set.");
    };
    await expectNotSent(await web.found(session, { tokens }), 500);
    expect(logged()).toContain("WEB_BASE_URL");
  });
});

describe("BP001_AC_10: the API's answer", () => {
  it("401 is logged without the token and answered 503, sent once; the next founding refreshes again", async () => {
    const web = container();
    const session = await signedIn(web.store);
    api = () => new Response(null, { status: 401 });
    const response = await web.found(session);
    expect(response.status).toBe(503);
    expect(sent).toHaveLength(1);
    expect(logged()).toBe("Founding: the API refused a token refreshed for it (401).");
    await expectNothingRevealed(response);
    api = () => Response.json({}, { status: 201 });
    expect((await web.found(session)).status).toBe(201);
    expect(sent[1].token).not.toBe(sent[0].token);
    expect(host.tokenRequests).toHaveLength(2);
  });

  // `AbortSignal.timeout` runs on a clock the tests do not control: the API's own is replaced by one they fire.
  it.each([
    ["does not come", () => new Promise<Response>(() => {})],
    ["stalls after its headers", () => new Response(new ReadableStream({ start: (stream) => stream.enqueue(new TextEncoder().encode("{")) }), { status: 201, headers: { "content-type": "application/json" } })],
  ])("is waited 10 s, and one that %s is a 502, sent once", async (_, answered) => {
    const web = container();
    const session = await signedIn(web.store);
    const limit = new AbortController();
    const real = AbortSignal.timeout.bind(AbortSignal);
    const timeout = vi.spyOn(AbortSignal, "timeout").mockImplementation((ms) => (ms === 10_000 ? limit.signal : real(ms)));
    const reached = new Promise<void>((resolve) => {
      api = async ({ init }) => {
        const signal = init.signal!;
        const aborted = new Promise<never>((_, reject) => signal.addEventListener("abort", () => reject(signal.reason)));
        aborted.catch(() => {});
        resolve();
        const response = await Promise.race([answered(), aborted]);
        // As `fetch` does: the signal ends the reading of the body too.
        return new Response(response.body!.pipeThrough(new TransformStream(), { signal }), response);
      };
    });
    const asked = web.found(session);
    let done = false;
    void asked.then(() => (done = true));
    await reached;
    await new Promise((resolve) => setTimeout(resolve, 50));
    expect(done).toBe(false);
    expect(timeout).toHaveBeenLastCalledWith(10_000);
    limit.abort(new DOMException("timeout", "TimeoutError"));
    const response = await asked;
    expect(response.status).toBe(502);
    expect(sent).toHaveLength(1);
    expect(logged()).toBe("Founding: no answer of the API.");
  });

  it.each([
    ["the token just sent", () => sent[0].token],
    ["the token held before", (session: Session) => session.data.api!.value],
    ["the refresh token just obtained", () => host.issued.at(-1)!],
    ["the account's identifier", () => accountOf("amina")],
  ])("that holds %s is a 502 without it, escaped or not", async (_, secret) => {
    const web = container();
    for (const escaped of [false, true]) {
      const session = await signedIn(web.store);
      sent.length = 0;
      api = () => {
        const value = secret(session);
        const text = escaped ? `\\u${value.charCodeAt(0).toString(16).padStart(4, "0")}${value.slice(1)}` : value;
        return new Response(`{"id":"${text}"}`, { status: 201, headers: { "content-type": "application/json" } });
      };
      const response = await web.found(session);
      expect(response.status).toBe(502);
      await expectNothingRevealed(response);
    }
  });

  it.each([200, 400, 403, 409, 422, 500])("%i is relayed with its body, and no other header", async (status) => {
    const web = container();
    const session = await signedIn(web.store);
    const body = { title: "Answer", errors: { organizationId: ["The reference must be a UUIDv7."] } };
    api = () => new Response(JSON.stringify(body), { status, headers: { "content-type": "application/problem+json", location: "/elsewhere" } });
    const response = await web.found(session);
    expect(response.status).toBe(status);
    expect(await response.json()).toEqual(body);
    expect([...response.headers.keys()].sort()).toEqual(["cache-control", "content-type"]);
  });
});

describe("BP001_AC_18: the author of a founding", () => {
  it("is a digest of the account's identifier, the same in every session of the account and in no other's", async () => {
    const web = container();
    const [one, again, other] = [await signedIn(web.store), await signedIn(web.store), await signedIn(web.store, "moussa")];
    const response = web.author(one);
    expect(response.status).toBe(200);
    expect(response.headers.get("cache-control")).toBe("no-store");
    await expectNothingRevealed(response);
    const { author } = (await response.json()) as { author: string };
    expect(author).toMatch(/^[A-Za-z0-9_-]{43}$/);
    expect(await container().authorOf(again)).toBe(author);
    expect(await web.authorOf(other)).not.toBe(author);
    // Still known once the token has expired, and nothing is refreshed.
    pass(700_000);
    expect(await web.authorOf(one)).toBe(author);
    expect(host.tokenRequests).toEqual([]);
  });

  it("is 401 when nobody is signed in, 503 when the session cannot be read or names no account", async () => {
    const web = container();
    expect(web.author().status).toBe(401);
    expect(web.author({ id: "A".repeat(43) } as Session).status).toBe(401);
    for (const value of ["opaque", "a.b.c", `a.${Buffer.from("null").toString("base64url")}.c`, `a.${Buffer.from('{"sub":""}').toString("base64url")}.c`]) {
      expect(web.author(web.store.create({ api: { value, expiresAt: clock + 1000 }, refreshToken: "r" })).status, value).toBe(503);
    }
    vi.spyOn(web.store, "read").mockImplementation(() => {
      throw new Error("database is locked");
    });
    expect(web.author({ id: "A".repeat(43) } as Session).status).toBe(503);
  });

  it("who is not the session's is refused with 412, an answer of its own: nothing refreshed, nothing sent", async () => {
    const web = container();
    const moussa = await signedIn(web.store, "moussa");
    const author = await web.authorOf(moussa);
    const amina = await signedIn(web.store);
    for (const wrong of [author, "", accountOf("amina")]) {
      await expectNotSent(await web.post(amina, { author: wrong, organizationId: REFERENCE, ...NAMES }), 412);
    }
    expect(host.tokenRequests).toEqual([]);
  });

  it("is not asked for without a session: 401", async () => {
    const response = await container().post(undefined, { author: "a", organizationId: REFERENCE, ...NAMES });
    expect(response.status).toBe(401);
    expect(sent).toEqual([]);
  });
});

describe("the body of a founding", () => {
  it.each([
    ["not JSON", "{"],
    ["not an object", "[]"],
    ["null", "null"],
    ["without an author", { organizationId: REFERENCE, ...NAMES }],
    ["without a reference", { author: "a", ...NAMES }],
    ["with a reference that is no text", { author: "a", organizationId: 1, ...NAMES }],
    ["with a company's name that is no text", { author: "a", organizationId: REFERENCE, ...NAMES, organizationName: 1 }],
    ["with a workspace's name that is no text", { author: "a", organizationId: REFERENCE, ...NAMES, workspaceName: {} }],
  ])("%s is a 400, before the session is read", async (_, body) => {
    const response = await container().post(undefined, body);
    expect(response.status).toBe(400);
    expect(sent).toEqual([]);
  });

  it("as large as what the proxy may cut short is a 413", async () => {
    expect((await container().post(undefined, "x".repeat(10 * 1024 * 1024))).status).toBe(413);
  });

  // As the API answers them (contract.md §2).
  it.each([["absent", undefined], ["null", null], ["empty", ""]])("whose names are %s goes to the API, whose 422 names both fields", async (_, name) => {
    api = ({ body }) => {
      const errors = Object.fromEntries(["organizationName", "workspaceName"].filter((field) => !body[field]).map((field) => [field, ["Refused."]]));
      return new Response(JSON.stringify({ errors }), { status: 422, headers: { "content-type": "application/problem+json" } });
    };
    const web = container();
    const session = await signedIn(web.store);
    const response = await web.post(session, { author: await web.authorOf(session), organizationId: REFERENCE, organizationName: name, workspaceName: name });
    expect(response.status).toBe(422);
    expect(await response.json()).toEqual({ errors: { organizationName: ["Refused."], workspaceName: ["Refused."] } });
  });
});

/** The body of an answer with this status, which reveals nothing. */
async function answered(response: Response, status = 200): Promise<Record<string, unknown>> {
  expect(response.status).toBe(status);
  expect(response.headers.get("cache-control")).toBe("no-store");
  await expectNothingRevealed(response, 2);
  return response.json() as Promise<Record<string, unknown>>;
}

/** An answer without a body: no reference, no company. */
async function expectNoAnswer(response: Response, status: number) {
  expect(response.status).toBe(status);
  expect(await response.clone().text()).toBe("");
  await expectNothingRevealed(response, 2);
}

const company = (id: string, name: string) => ({ id, name, status: "declared" });
const OTHER = "01890a5d-ac96-774b-bcce-b302099a8058";
const THIRD = "01890a5d-ac96-774b-bcce-b302099a8059";

describe("BP001_AC_25: the opening of a founding", () => {
  beforeEach(() => void (api = operations));

  it("gives the account's reference with its author, the same to a second page and at the same moment", async () => {
    const web = container();
    const session = await signedIn(web.store);
    const [first, second] = await Promise.all([web.open(session), container().open(session)]);
    const body = await answered(first);
    expect(body).toEqual({ reference: expect.stringMatching(UUID_V7), author: await web.authorOf(session) });
    expect(await answered(second)).toEqual(body);
    expect(await answered(await web.open(await signedIn(web.store)))).toEqual(body);
    expect(sent[0]).toMatchObject({ url: `${API}/api/v1/founding-references`, init: { method: "POST", redirect: "error", cache: "no-store" } });
    expect(sent[0].body).toEqual({ proposedId: expect.stringMatching(UUID_V7) });
    expect(new Set(sent.map((call) => call.body.proposedId)).size).toBe(3);
    // Nothing is founded: the token held serves, and is not refreshed.
    expect(sent.at(-1)!.token).toBe(host.issued.at(-2));
    expect(host.tokenRequests).toEqual([]);
  });

  it("answers every company not shown before, though the highest reference is unused", async () => {
    const web = container();
    const session = await signedIn(web.store);
    // A first page is read before a late commit; another page then goes on to the next reference, twice.
    const { reference: one } = (await answered(await web.open(session))) as { reference: string };
    references.commit("amina", one, "Kouassi BTP");
    const { reference: two } = (await answered(await web.open(session, { shown: [one] }))) as { reference: string };
    references.commit("amina", two, "Yao Bâtiment");
    const { reference: three } = (await answered(await web.open(session, { shown: [two, one] }))) as { reference: string };
    expect(new Set([one, two, three]).size).toBe(3);

    expect(await answered(await web.open(session))).toEqual({ organizations: [company(two, "Yao Bâtiment"), company(one, "Kouassi BTP")] });
    expect(await answered(await web.open(session, { shown: [two] }))).toEqual({ organizations: [company(one, "Kouassi BTP")] });
    // Shown both, in any letter case: the unused reference, still the same.
    expect(await answered(await web.open(session, { shown: [one.toUpperCase(), two] }))).toMatchObject({ reference: three });
  });

  it("answers the company under the reference, then follows it once it was shown", async () => {
    const web = container();
    const session = await signedIn(web.store);
    const { reference } = (await answered(await web.open(session))) as { reference: string };
    references.commit("amina", reference, "Kouassi BTP");
    expect(await answered(await web.open(session))).toEqual({ organizations: [company(reference, "Kouassi BTP")] });
    sent.length = 0;
    const next = await answered(await web.open(session, { shown: [reference] }));
    expect(next).toEqual({ reference: expect.stringMatching(UUID_V7), author: await web.authorOf(session) });
    expect(next.reference).not.toBe(reference);
    expect(sent.map((call) => call.body.follows)).toEqual([undefined, reference]);
    expect(sent[0].body.proposedId).not.toBe(sent[1].body.proposedId);
  });

  it("answers a company founded between its two calls", async () => {
    const web = container();
    const session = await signedIn(web.store);
    references.give("amina", { proposedId: REFERENCE });
    references.commit("amina", REFERENCE, "Kouassi BTP");
    api = (call, caller) => {
      if (call.body.follows) {
        references.give(caller, { proposedId: OTHER, follows: REFERENCE });
        references.commit(caller, OTHER, "Yao Bâtiment");
      }
      return operations(call, caller);
    };
    expect(await answered(await web.open(session, { shown: [REFERENCE] }))).toEqual({ organizations: [company(OTHER, "Yao Bâtiment")] });
  });

  it("follows the page's reference after a 409, and each next one already shown", async () => {
    const web = container();
    const session = await signedIn(web.store);
    references.give("amina", { proposedId: REFERENCE });
    // Nothing recorded after it: the same reference, whose founding is still outstanding.
    expect(await answered(await web.open(session, { follows: REFERENCE }))).toMatchObject({ reference: REFERENCE });
    references.commit("amina", REFERENCE, "Kouassi BTP");
    references.give("amina", { proposedId: OTHER, follows: REFERENCE });
    references.commit("amina", OTHER, "Yao Bâtiment");
    references.give("amina", { proposedId: THIRD, follows: OTHER });
    sent.length = 0;
    expect(await answered(await web.open(session, { shown: [REFERENCE, OTHER], follows: REFERENCE }))).toMatchObject({ reference: THIRD });
    expect(sent.map((call) => call.body.follows)).toEqual([REFERENCE, OTHER]);
    // Two late 409 for one reference: the same next one, even once it was founded.
    expect(await answered(await web.open(session, { shown: [REFERENCE], follows: REFERENCE }))).toEqual({ organizations: [company(OTHER, "Yao Bâtiment")] });
  });

  const valid = { id: OTHER, organization: null, previousOrganizations: [] };
  const json = (value: unknown, status = 200) => () => Response.json(value, { status });
  const failures: [string, (call: Sent) => Response | Promise<Response>][] = [
    ["400", () => new Response(null, { status: 400 })],
    ["409", json({ title: "The reference is in use." }, 409)],
    ["422", json({ errors: {} }, 422)],
    ["500", () => new Response(null, { status: 500 })],
    ["201 with a valid body", json(valid, 201)],
    ["no answer", () => Promise.reject(new TypeError("fetch failed"))],
    ["200 without a body", () => new Response(null)],
    ["200 that is not JSON", () => new Response("<p>", { headers: { "content-type": "text/html" } })],
    ["200 that is null", json(null)],
    ["a reference that is no UUIDv7", json({ ...valid, id: "01890a5d-ac96-474b-bcce-b302099a8057" })],
    ["no reference", json({ ...valid, id: undefined })],
    ["no organization, neither one nor null", json({ ...valid, organization: undefined })],
    ["a company under another reference", json({ ...valid, organization: company(THIRD, "Kouassi BTP") })],
    ["no earlier companies, not even an empty list", json({ ...valid, previousOrganizations: undefined })],
    ["earlier companies that are no list", json({ ...valid, previousOrganizations: {} })],
    ["an earlier company without a name", json({ ...valid, previousOrganizations: [{ id: THIRD, status: "declared" }] })],
    ["an earlier company of an unknown status", json({ ...valid, previousOrganizations: [{ ...company(THIRD, "Kouassi BTP"), status: "closed" }] })],
    ["its own reference as an earlier company, shown already", json({ ...valid, previousOrganizations: [company(OTHER.toUpperCase(), "Kouassi BTP")] })],
    ["the same earlier company twice, shown already", json({ ...valid, id: THIRD, previousOrganizations: [company(OTHER, "Kouassi BTP"), company(OTHER.toUpperCase(), "Yao Bâtiment")] })],
    ["the token", (call) => Response.json({ ...valid, previousOrganizations: [company(THIRD, call.token)] })],
    ["the account's identifier", json({ ...valid, previousOrganizations: [company(THIRD, accountOf("amina"))] })],
  ];

  it.each(failures)("gives no reference when the first call is answered %s", async (_, failure) => {
    const web = container();
    const session = await signedIn(web.store);
    api = failure;
    await expectNoAnswer(await web.open(session, { shown: [OTHER] }), 502);
    expect(sent).toHaveLength(1);
  });

  it.each(failures)("gives no reference when the second call is answered %s", async (_, failure) => {
    const web = container();
    const session = await signedIn(web.store);
    api = (call) => (call.body.follows ? failure(call) : Response.json({ ...valid, id: REFERENCE, organization: company(REFERENCE, "Kouassi BTP") }));
    await expectNoAnswer(await web.open(session, { shown: [REFERENCE, OTHER] }), 502);
    expect(sent).toHaveLength(2);
  });

  it("ends when the API answers the same company again and again", async () => {
    const web = container();
    const session = await signedIn(web.store);
    api = json({ ...valid, id: REFERENCE, organization: company(REFERENCE, "Kouassi BTP") });
    await expectNoAnswer(await web.open(session, { shown: [REFERENCE] }), 502);
    expect(sent).toHaveLength(2);
  });

  it("gives no reference under which it has just been told of a company", async () => {
    const web = container();
    const session = await signedIn(web.store);
    api = ({ body }) => Response.json({ ...valid, id: REFERENCE, organization: body.follows ? null : company(REFERENCE, "Kouassi BTP") });
    await expectNoAnswer(await web.open(session, { shown: [REFERENCE] }), 502);
    expect(sent).toHaveLength(2);
  });

  it.each([
    ["unused", null],
    ["with its company", company(REFERENCE, "Kouassi BTP")],
  ])("gives no reference when the second call answers an earlier company of the first, %s", async (_, organization) => {
    const web = container();
    const session = await signedIn(web.store);
    const first = { id: OTHER, organization: company(OTHER, "Yao Bâtiment"), previousOrganizations: [company(REFERENCE, "Kouassi BTP")] };
    // A third call would be given a reference: the second answer must end the opening.
    api = ({ body }) => Response.json(body.follows === undefined ? first : body.follows === OTHER ? { ...valid, id: REFERENCE, organization } : { ...valid, id: THIRD });
    await expectNoAnswer(await web.open(session, { shown: [REFERENCE, OTHER] }), 502);
    expect(sent.map((call) => call.body.follows)).toEqual([undefined, OTHER]);
    expect(logged()).toBe("Founding: the reference given is not the contract's answer.");
  });

  it("logs an answer that is refused as refused, and a failure of the API by its status", async () => {
    const web = container();
    const session = await signedIn(web.store);
    const html = (status: number) => () => new Response("<p>", { status, headers: { "content-type": "text/html" } });
    const refused = "Founding: POST founding-references answered, but the answer was refused.";
    const cases: [(call: Sent) => Response, string][] = [
      [html(200), refused],
      [({ token }) => Response.json({ ...valid, previousOrganizations: [company(THIRD, token)] }), refused],
      [() => new Response(null), refused],
      [json(valid, 201), refused],
      [html(401), refused],
      [json({ title: "Not Found" }, 404), refused],
      [html(500), "Founding: POST founding-references not answered: status 500."],
    ];
    for (const [given] of cases) {
      api = given;
      await expectNoAnswer(await web.open(session), 502);
    }
    expect(logged().split("\n")).toEqual(cases.map(([, line]) => line));
  });

  it("is a 401 when the API refuses the token, or the session is over", async () => {
    const web = container();
    const session = await signedIn(web.store);
    api = () => new Response(null, { status: 401 });
    await expectNoAnswer(await web.open(session), 401);
    // The session's token expires, and its refresh is refused.
    pass(700_000);
    host.endSessions();
    sent.length = 0;
    await expectNoAnswer(await web.open(session), 401);
    expect(sent).toEqual([]);
  });

  it("is a 503 when the session cannot be refreshed", async () => {
    const web = container();
    const session = await signedIn(web.store);
    pass(700_000);
    host.intercept(() => ({ status: 503, headers: {}, body: "" }));
    await expectNoAnswer(await web.open(session), 503);
    expect(sent).toEqual([]);
  });

  it("is a 503, logged, when the store fails during the refresh", async () => {
    const web = container();
    const session = await signedIn(web.store);
    pass(700_000);
    vi.spyOn(web.store, "acquireLease").mockImplementation(() => {
      throw new Error("database is locked");
    });
    await expectNoAnswer(await web.open(session), 503);
    expect(logged()).toBe("Founding: the session could not be refreshed.");
  });

  it("is refused without the session's author, before anything is refreshed or sent", async () => {
    const web = container();
    const moussa = await web.authorOf(await signedIn(web.store, "moussa"));
    const session = await signedIn(web.store);
    pass(700_000);
    for (const author of [moussa, "", accountOf("amina")]) await expectNoAnswer(await web.open(session, { author }), 412);
    await expectNoAnswer(await web.open(session, { author: undefined }), 400);
    await expectNoAnswer(await web.openWith(undefined, { author: moussa, shown: [] }), 401);
    expect(sent).toEqual([]);
    expect(host.tokenRequests).toEqual([]);
  });

  it.each([
    ["not JSON", "{"],
    ["not an object", "[]"],
    ["without what was shown", { author: "a" }],
    ["with what was shown not a list", { author: "a", shown: REFERENCE }],
    ["with something shown that is no UUID", { author: "a", shown: ["x"] }],
    ["with a reference to follow that is no UUID", { author: "a", shown: [], follows: "x" }],
  ])("whose body is %s is a 400", async (_, body) => {
    expect((await container().openWith(undefined, body)).status).toBe(400);
    expect(sent).toEqual([]);
  });
});

describe("BP001_AC_24: the read of a founding's outcome", () => {
  beforeEach(() => {
    api = operations;
    references.give("amina", { proposedId: REFERENCE });
  });

  it("tells the company, its absence and a failed read apart, and never founds", async () => {
    const web = container();
    const session = await signedIn(web.store);
    await expectNoAnswer(await web.read(session, REFERENCE), 404);
    references.commit("amina", REFERENCE, "Kouassi BTP");
    expect(await answered(await web.read(session, REFERENCE))).toEqual(company(REFERENCE, "Kouassi BTP"));
    expect(await answered(await web.read(session, REFERENCE.toUpperCase()))).toEqual(company(REFERENCE, "Kouassi BTP"));
    api = () => new Response(null, { status: 503 });
    await expectNoAnswer(await web.read(session, REFERENCE), 502);
    expect(sent.map(({ url, init }) => [init.method, url, init.body])).toEqual(Array(4).fill(["GET", `${API}/api/v1/organizations/${REFERENCE}`, undefined]));
  });

  it.each<[string, (call: Sent) => Response | Promise<Response>]>([
    ["a 404 that holds JSON", () => Response.json({ title: "Not Found" }, { status: 404 })],
    ["a 404 that holds HTML", () => new Response("<p>", { status: 404, headers: { "content-type": "text/html" } })],
    ["a 500", () => new Response(null, { status: 500 })],
    ["no answer", () => Promise.reject(new TypeError("fetch failed"))],
    ["a 200 without a body", () => new Response(null)],
    ["a 204", () => new Response(null, { status: 204 })],
    ["another company", () => Response.json(company(OTHER, "Kouassi BTP"))],
    ["a company without a name", () => Response.json({ id: REFERENCE, status: "declared" })],
    ["a company named by the token", ({ token }) => Response.json(company(REFERENCE, token))],
  ])("could not be read when the API gives %s", async (_, failure) => {
    const web = container();
    const session = await signedIn(web.store);
    api = failure;
    await expectNoAnswer(await web.read(session, REFERENCE), 502);
    expect(sent).toHaveLength(1);
  });

  it("is a 401 when the API refuses the token", async () => {
    const web = container();
    const session = await signedIn(web.store);
    api = () => new Response(null, { status: 401 });
    await expectNoAnswer(await web.read(session, REFERENCE), 401);
  });

  it("is refused without the session's author, or for what is no reference: nothing sent", async () => {
    const web = container();
    const moussa = await web.authorOf(await signedIn(web.store, "moussa"));
    const session = await signedIn(web.store);
    await expectNoAnswer(await web.read(session, REFERENCE, moussa), 412);
    await expectNoAnswer(await web.readWith(session, REFERENCE, ""), 400);
    for (const wrong of ["x", "..", `${REFERENCE}/x`]) await expectNoAnswer(await web.read(session, wrong), 400);
    await expectNoAnswer(await web.readWith(undefined, REFERENCE, "?author=a"), 401);
    expect(sent).toEqual([]);
  });

  // `AbortSignal.timeout` runs on a clock the tests do not control: the API's own is replaced by one they fire.
  it("and the opening wait 10 s for the API, then could not be read", async () => {
    const web = container();
    const session = await signedIn(web.store);
    const real = AbortSignal.timeout.bind(AbortSignal);
    for (const ask of [() => web.read(session, REFERENCE), () => web.open(session)]) {
      const limit = new AbortController();
      vi.spyOn(AbortSignal, "timeout").mockImplementation((ms) => (ms === 10_000 ? limit.signal : real(ms)));
      const reached = new Promise<void>((resolve) => {
        api = ({ init }) => {
          resolve();
          return new Promise((_, reject) => init.signal!.addEventListener("abort", () => reject(init.signal!.reason)));
        };
      });
      const asked = ask();
      await reached;
      limit.abort(new DOMException("timeout", "TimeoutError"));
      await expectNoAnswer(await asked, 502);
    }
  });
});

// The real host's account identifiers are UUIDv7, as the references are: one could stand in a reference's place.
describe("BP001_AC_18: the account's identifier, in any letter case, in place of a reference, a company or a name", () => {
  const ACCOUNT = "01890a5d-ac96-774b-bcce-b302099a80ff";
  const session = (store: SessionStore) =>
    store.create({ api: { value: `a.${Buffer.from(JSON.stringify({ sub: ACCOUNT })).toString("base64url")}.c`, expiresAt: clock + 600_000 }, refreshToken: "a-refresh-token" });
  /** The API's answer, whatever the token: this one is not the fake host's. */
  function answering(value: unknown) {
    host = { ...host, apiCaller: () => "amina" };
    api = () => Response.json(value);
  }
  async function expectWithheld(response: Response) {
    expect(response.status).toBe(502);
    expect(await response.text()).toBe("");
    expect(logged().toLowerCase()).not.toContain(ACCOUNT);
  }

  it.each([ACCOUNT, ACCOUNT.toUpperCase()])("is given by neither route: %s", async (id) => {
    const web = container();
    const held = session(web.store);
    const nothing = { organization: null, previousOrganizations: [] };
    for (const value of [
      { ...nothing, id },
      { ...nothing, id, organization: company(id, "Kouassi BTP") },
      { ...nothing, id: OTHER, previousOrganizations: [company(id, "Kouassi BTP")] },
      { ...nothing, id: OTHER, previousOrganizations: [company(THIRD, `Chez ${id}`)] },
    ]) {
      answering(value);
      await expectWithheld(await web.open(held));
    }
    answering(company(id, "Kouassi BTP"));
    await expectWithheld(await web.read(held, id));
    answering(company(REFERENCE, id));
    await expectWithheld(await web.read(held, REFERENCE));
  });
});

describe("the founding's Route Handlers", () => {
  const CSRF = { "X-CSRF": "1" };

  beforeEach(() => {
    vi.stubEnv("API_BASE_URL", API);
    vi.stubEnv("IDENTITY_BASE_URL", IDENTITY);
    vi.stubEnv("SESSION_DATABASE_PATH", join(dir, "routes.db"));
    vi.stubEnv("WEB_BASE_URL", WEB);
    vi.stubEnv("IDENTITY_CLIENT_PRIVATE_KEY", KEYS.privatePem);
    vi.stubEnv("WEB_KNOWN_PROXY", PROXY);
  });

  afterEach(() => {
    closeSessionStore();
    vi.unstubAllEnvs();
    vi.unstubAllGlobals();
  });

  it("found for the person whose cookie the request carries, and refuse a request without the CSRF header", async () => {
    // The real clocks: the routes give no other.
    const real = fakeHost();
    host = real;
    const identity = real.asFetch();
    vi.stubGlobal("fetch", (input: RequestInfo | URL, init?: RequestInit) => (String(input).startsWith(API) ? callApi(input, init) : identity(input, init)));
    const browser = createBrowser(real);
    expect((await browser.visit(async (request) => authorRoute(request), "/bff/founding/author")).status).toBe(401);
    await browser.signIn();
    const { author } = (await (await browser.visit(async (request) => authorRoute(request), "/bff/founding/author")).json()) as { author: string };
    const body = JSON.stringify({ author, organizationId: REFERENCE, ...NAMES });
    const withBody = (headers: Record<string, string>) =>
      browser.visit((request) => foundingRoute(new NextRequest(request, { body })), "/bff/founding", { method: "POST", headers });
    expect((await withBody({})).status).toBe(403);
    expect(sent).toEqual([]);
    expect((await withBody(CSRF)).status).toBe(201);
    expect(sent).toHaveLength(1);

    // The opening, then the read of what came of its reference.
    const founding = api;
    api = operations;
    const open = (headers: Record<string, string>) =>
      browser.visit((request) => openingRoute(new NextRequest(request, { body: JSON.stringify({ author, shown: [] }) })), "/bff/founding/opening", { method: "POST", headers });
    expect((await open({})).status).toBe(403);
    const opened = await open(CSRF);
    expect(opened.status).toBe(200);
    const { reference } = (await opened.json()) as { reference: string };
    const read = await browser.visit((request) => readingRoute(request, { params: Promise.resolve({ reference }) }), `/bff/founding/${reference}?author=${author}`);
    expect(read.status).toBe(404);
    sent.length = 1;
    api = founding;

    // 21 s between Node.js receiving the request and the handler's start, as a slow body takes.
    const clock = performance.now.bind(performance);
    const late = await browser.visit(
      (request) => {
        vi.spyOn(performance, "now").mockImplementation(() => clock() + 21_000);
        return foundingRoute(new NextRequest(request, { body }));
      },
      "/bff/founding",
      { method: "POST", headers: CSRF },
    );
    expect(late.status).toBe(503);
    expect(sent).toHaveLength(1);
  });
});
