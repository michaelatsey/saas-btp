import { readMeans, readOperator } from "@saas-btp/identity-client";
import NetInfo, { type NetInfoState } from "@react-native-community/netinfo";

import { createClients } from "@/clients";
import { SIGN_IN_MESSAGES } from "@/features/access-platform/sign-in-messages";
import { createSession, type Session } from "@/session/session";

import { createFakeIdentityHost, createMemoryStore } from "../fake-identity-host";

const ORIGIN = "https://identity.example.test";
const RETURN = "https://app.example.test/field/sign-in/return";
const MINUTE = 60_000;

/** A device: its clock, its connection, its secure store, its browser, and the host. A new `start` is a new process. */
function device({ leewayMs = 0 }: { leewayMs?: number } = {}) {
  const clock = { at: 1_800_000_000_000 };
  const now = () => clock.at;
  const host = createFakeIdentityHost({ origin: ORIGIN, redirectUri: RETURN, now, leewayMs });
  const store = createMemoryStore();
  const network = { connected: true };
  const opened: string[] = [];
  /** What the page does once open; by default the person signs in and the browser comes back. */
  const page = { visit: async (url: string, session: Session): Promise<void> => session.handleReturn(host.authorize(url)) };
  const start = (signInReturnUrl: string | undefined = RETURN): Session => {
    const session: Session = createSession({
      config: { identityBaseUrl: ORIGIN, signInReturnUrl },
      store,
      now,
      fetch: host.fetch,
      isConnected: async () => network.connected,
      openPage: async (url) => {
        opened.push(url);
        await page.visit(url, session);
      },
      graceMs: 0,
    });
    return session;
  };
  return { clock, host, store, network, opened, page, start, returned: undefined as string | undefined };
}

async function signedIn(options?: Parameters<typeof device>[0]) {
  const d = device(options);
  const session = d.start();
  await session.signIn();
  expect(session.view()).toMatchObject({ account: "signed-in", signIn: "idle" });
  d.host.tokenRequests.length = 0;
  return { ...d, session };
}

let logged: jest.SpyInstance[];
beforeEach(() => {
  logged = (["error", "warn", "log", "info", "debug"] as const).map((level) => jest.spyOn(console, level).mockImplementation(() => undefined));
});
afterEach(() => {
  jest.useRealTimers();
  jest.restoreAllMocks();
});
const everythingLogged = () => logged.flatMap((spy) => spy.mock.calls.flat().map((value) => (value instanceof Error ? `${value.message} ${value.stack}` : JSON.stringify(value)))).join("\n");

describe("signing in", () => {
  it("BP002_AC_07_offline_opens_no_page_sends_nothing_and_says_it_needs_the_network", async () => {
    const d = device();
    d.network.connected = false;
    const session = d.start();
    await session.signIn();
    expect(d.opened).toEqual([]);
    expect(d.host.tokenRequests).toEqual([]);
    expect(session.view()).toMatchObject({ account: "signed-out", signIn: "offline" });
    expect(SIGN_IN_MESSAGES.offline).toBe("La connexion à votre compte demande du réseau. Réessayez une fois connecté.");
    // Nothing leaves by itself once the network is back.
    d.network.connected = true;
    await session.accessToken("api");
    expect(d.opened).toEqual([]);
    expect(d.host.tokenRequests).toEqual([]);
  });

  it("BP002_AC_07_a_return_that_arrives_offline_sends_no_code", async () => {
    const d = device();
    d.page.visit = async (url, session) => {
      d.network.connected = false;
      d.returned = d.host.authorize(url);
      await session.handleReturn(d.returned);
    };
    const session = d.start();
    await session.signIn();
    d.network.connected = true;
    await session.accessToken("api");
    expect(session.view()).toMatchObject({ account: "signed-out", signIn: "offline", returns: 1 });
    expect(d.host.tokenRequests).toEqual([]);
    // Nor when Android gives the same link again to a new process, connected: the person starts again.
    const restarted = d.start();
    await restarted.handleReturn(d.returned!);
    expect(restarted.view()).toMatchObject({ account: "signed-out", signIn: "idle" });
    expect(d.host.tokenRequests).toEqual([]);
  });

  it("BP002_AC_07_a_connection_lost_while_the_request_is_written_opens_no_page", async () => {
    const d = device();
    const write = d.store.setItemAsync;
    d.store.setItemAsync = async (key, value) => {
      await write(key, value);
      d.network.connected = false;
    };
    const session = d.start();
    await session.signIn();
    expect(session.view()).toMatchObject({ account: "signed-out", signIn: "offline" });
    expect(d.opened).toEqual([]);
    expect(d.host.tokenRequests).toEqual([]);
  });

  it("BP002_AC_07_a_connection_lost_while_the_request_is_deleted_sends_no_code", async () => {
    const d = device();
    const remove = d.store.deleteItemAsync;
    d.store.deleteItemAsync = async (key) => {
      await remove(key);
      d.network.connected = false;
    };
    const session = d.start();
    await session.signIn();
    expect(d.opened).toHaveLength(1);
    expect(session.view()).toMatchObject({ account: "signed-out", signIn: "offline" });
    expect(d.host.tokenRequests).toEqual([]);
  });

  it("BP002_AC_07_a_connection_not_known_yet_is_waited_for_before_the_page_and_before_a_refresh", async () => {
    const d = device();
    const known = (isConnected: boolean | null) => ({ isConnected }) as unknown as NetInfoState;
    let tell: ((state: NetInfoState) => void) | undefined;
    jest.spyOn(NetInfo, "fetch").mockImplementation(async () => known(null));
    jest.spyOn(NetInfo, "addEventListener").mockImplementation((listener) => {
      tell = listener;
      return () => (tell = undefined);
    });
    const settle = () => new Promise((resolve) => setTimeout(resolve, 5));
    // The session's own reading of the connection, through NetInfo.
    const session: Session = createSession({
      config: { identityBaseUrl: ORIGIN, signInReturnUrl: RETURN },
      store: d.store,
      now: () => d.clock.at,
      fetch: d.host.fetch,
      openPage: async (url) => {
        d.opened.push(url);
        await session.handleReturn(d.host.authorize(url));
      },
      graceMs: 0,
    });
    const signingIn = session.signIn();
    await settle();
    expect(tell).toBeDefined();
    expect(d.opened).toEqual([]);
    jest.mocked(NetInfo.fetch).mockImplementation(async () => known(true));
    tell!(known(true));
    await signingIn;
    expect(session.view().account).toBe("signed-in");

    d.clock.at += 11 * MINUTE;
    d.host.tokenRequests.length = 0;
    jest.mocked(NetInfo.fetch).mockImplementation(async () => known(null));
    const refreshing = session.accessToken("api");
    await settle();
    expect(tell).toBeDefined();
    expect(d.host.tokenRequests).toEqual([]);
    tell!(known(true));
    expect(await refreshing).toHaveProperty("token");
    expect(d.host.tokenRequests).toHaveLength(1);
  });

  it("asks for a code with S256, a long state and the four scopes, and gives the tokens to the secure store only", async () => {
    const d = device();
    const session = d.start();
    await session.signIn();
    // The fake host refuses any other request (authorize) and checks the verifier at the exchange.
    expect(d.opened).toHaveLength(1);
    expect(new URL(d.opened[0]).searchParams.get("state")!.length).toBeGreaterThanOrEqual(43);
    expect(d.host.tokenRequests).toMatchObject([{ grant: "authorization_code", scope: null }]);
    expect(session.view()).toEqual({ account: "signed-in", signIn: "idle", returns: 0 });
    const [, api, refresh] = d.host.issued;
    expect(await session.accessToken("api")).toEqual({ token: api });
    // The pending request is gone, and the return is known by its digest only.
    expect([...d.store.values.keys()].sort()).toEqual(["handled-return", "session"]);
    expect(d.store.values.get("handled-return")).toMatch(/^"[0-9a-f]{64}"$/);
    expect(d.store.values.get("session")).toContain(refresh);
  });

  it("makes a new state and a new challenge for each request", async () => {
    const d = device();
    d.page.visit = async () => undefined;
    const session = d.start();
    await session.signIn();
    await session.signIn();
    const [first, second] = d.opened.map((url) => new URL(url).searchParams);
    expect(first.get("state")).not.toBe(second.get("state"));
    expect(first.get("code_challenge")).not.toBe(second.get("code_challenge"));
  });

  it("opens one page when it is asked twice at once", async () => {
    const d = device();
    const session = d.start();
    await Promise.all([session.signIn(), session.signIn()]);
    expect(d.opened).toHaveLength(1);
  });

  it("completes a sign-in whose application ended while the page was open", async () => {
    const d = device();
    d.page.visit = async () => undefined;
    await d.start().signIn();
    const restarted = d.start();
    await restarted.handleReturn(d.host.authorize(d.opened[0]));
    expect(restarted.view()).toMatchObject({ account: "signed-in", signIn: "idle" });
  });

  it("refuses a return that no request waits for", async () => {
    const d = device();
    const session = d.start();
    await session.handleReturn(`${RETURN}?code=forged&state=forged`);
    expect(session.view()).toEqual({ account: "signed-out", signIn: "stale", returns: 1 });
    expect(d.host.tokenRequests).toEqual([]);
  });

  it("refuses a return with another state, and still completes the genuine one", async () => {
    const d = device();
    d.page.visit = async () => undefined;
    const session = d.start();
    await session.signIn();
    const genuine = d.host.authorize(d.opened[0]);
    for (const forged of [`${RETURN}?code=forged&state=forged`, `${RETURN}?code=forged`, `${RETURN}?error=access_denied`, RETURN]) {
      await session.handleReturn(forged);
      expect(session.view()).toMatchObject({ account: "signed-out", signIn: "stale" });
    }
    expect(d.host.tokenRequests).toEqual([]);
    await session.handleReturn(genuine);
    expect(session.view()).toMatchObject({ account: "signed-in", signIn: "idle" });
  });

  it("refuses a request older than one hour", async () => {
    const d = device();
    d.page.visit = async () => undefined;
    const session = d.start();
    await session.signIn();
    const late = d.host.authorize(d.opened[0]);
    d.clock.at += 61 * MINUTE;
    await session.handleReturn(late);
    expect(session.view()).toMatchObject({ account: "signed-out", signIn: "stale" });
    expect(d.host.tokenRequests).toEqual([]);
    expect(d.store.values.has("pending-sign-in")).toBe(false);
  });

  it("completes the page left open after the person started again, whichever returns", async () => {
    for (const which of [0, 1]) {
      const d = device();
      d.page.visit = async () => undefined;
      const session = d.start();
      await session.signIn();
      await session.signIn();
      expect(d.opened).toHaveLength(2);
      await session.handleReturn(d.host.authorize(d.opened[which]));
      expect(session.view()).toMatchObject({ account: "signed-in", signIn: "idle" });
      expect(d.store.values.has("pending-sign-in")).toBe(false);
    }
  });

  it("keeps five requests at most, and deletes an expired one at the next start", async () => {
    const d = device();
    d.page.visit = async () => undefined;
    const session = d.start();
    for (let i = 0; i < 6; i++) await session.signIn();
    expect(JSON.parse(d.store.values.get("pending-sign-in")!)).toHaveLength(5);
    d.clock.at += 61 * MINUTE;
    await d.start().accessToken("api");
    expect(d.store.values.has("pending-sign-in")).toBe(false);
  });

  it("opens no page for a person signed in by an earlier page meanwhile", async () => {
    const d = device();
    d.page.visit = async () => undefined;
    let connection = async () => true;
    const session = createSession({
      config: { identityBaseUrl: ORIGIN, signInReturnUrl: RETURN },
      store: d.store,
      now: () => d.clock.at,
      fetch: d.host.fetch,
      isConnected: () => connection(),
      openPage: async (url) => void d.opened.push(url),
      graceMs: 0,
    });
    await session.signIn();
    // The next sign-in waits for the connection; the first page's return comes in between.
    let answer!: (connected: boolean) => void;
    const waiting = new Promise<void>((asked) => {
      connection = () => {
        connection = async () => true;
        asked();
        return new Promise((resolve) => (answer = resolve));
      };
    });
    const again = session.signIn();
    await waiting;
    await session.handleReturn(d.host.authorize(d.opened[0]));
    answer(true);
    await again;
    expect(d.opened).toHaveLength(1);
    expect(session.view()).toMatchObject({ account: "signed-in", signIn: "idle" });
    expect(d.store.values.has("pending-sign-in")).toBe(false);
  });

  it("forgets the problem of a sign-in whose screen was left while it was under way", async () => {
    const d = device();
    d.page.visit = async (_url, session) => session.dismiss();
    const session = d.start();
    await session.signIn();
    expect(session.view().signIn).toBe("idle");
    d.page.visit = async () => undefined;
    await session.signIn();
    expect(session.view().signIn).toBe("closed");
  });

  it("says nothing of a return already handled, given again after the session ended", async () => {
    const d = device();
    d.page.visit = async () => undefined;
    const first = d.start();
    await first.signIn();
    const url = d.host.authorize(d.opened[0]);
    await first.handleReturn(url);
    d.host.endSessions();
    d.clock.at += 11 * MINUTE;
    expect(await first.accessToken("api")).toEqual({ none: "signed-out" });
    const restarted = d.start();
    await restarted.handleReturn(url);
    expect(restarted.view()).toEqual({ account: "signed-out", signIn: "idle", returns: 0 });
  });

  it("says so when the page is left, and completes the return that comes later", async () => {
    const d = device();
    d.page.visit = async () => undefined;
    const session = d.start();
    await session.signIn();
    expect(session.view()).toMatchObject({ account: "signed-out", signIn: "closed" });
    await session.handleReturn(d.host.authorize(d.opened[0]));
    expect(session.view()).toMatchObject({ account: "signed-in", signIn: "idle" });
  });

  it("makes one exchange of a return delivered twice, at once or later", async () => {
    const d = device();
    d.page.visit = async () => undefined;
    const session = d.start();
    await session.signIn();
    const url = d.host.authorize(d.opened[0]);
    await Promise.all([session.handleReturn(url), session.handleReturn(url)]);
    // Android gives the opening link again to an application restarted from its recent tasks.
    const restarted = d.start();
    await restarted.handleReturn(url);
    expect(d.host.tokenRequests).toHaveLength(1);
    for (const each of [session, restarted]) expect(each.view()).toEqual({ account: "signed-in", signIn: "idle", returns: 0 });
  });

  it("ends on a failure when the host answers with an error, or the exchange fails, and never sends a code twice", async () => {
    const lost = () => Promise.reject(new TypeError("Network request failed"));
    const page = () => new Response("<html>", { status: 200, headers: { "content-type": "text/html" } });
    const fault = () => new Response("{}", { status: 503 });
    for (const answer of [lost, page, fault]) {
      const d = device();
      d.host.interceptors.push(answer);
      const session = d.start();
      await session.signIn();
      expect(session.view()).toMatchObject({ account: "signed-out", signIn: "failed" });
      expect(d.host.tokenRequests).toHaveLength(1);
      expect([...d.store.values.keys()]).toEqual(["handled-return"]);
    }
    const refused = device();
    refused.page.visit = (url, session) => session.handleReturn(`${RETURN}?error=access_denied&state=${new URL(url).searchParams.get("state")}`);
    const session = refused.start();
    await session.signIn();
    expect(session.view()).toMatchObject({ account: "signed-out", signIn: "failed" });
    expect(refused.host.tokenRequests).toEqual([]);
  });

  it("signs nobody in on an answer without its fields, or without a scope that was asked", async () => {
    const whole = { access_token: "a", token_type: "Bearer", expires_in: 600, refresh_token: "r" };
    for (const change of [{ access_token: undefined }, { access_token: 1 }, { token_type: "mac" }, { expires_in: "600" }, { expires_in: 0 }, { refresh_token: undefined }, { scope: "api identity" }]) {
      const d = device();
      d.host.interceptors.push(() => new Response(JSON.stringify({ ...whole, ...change }), { status: 200 }));
      const session = d.start();
      await session.signIn();
      expect({ change, ...session.view() }).toMatchObject({ change, account: "signed-out", signIn: "failed" });
      expect([...d.store.values.keys()]).toEqual(["handled-return"]);
    }
  });

  it("says so when the page cannot open, and when this version has no return address", async () => {
    const d = device();
    d.page.visit = () => Promise.reject(new Error("No matching browser activity found"));
    const session = d.start();
    await session.signIn();
    expect(session.view()).toMatchObject({ account: "signed-out", signIn: "unopened" });

    const without = createSession({ config: { identityBaseUrl: ORIGIN }, store: d.store, fetch: d.host.fetch, isConnected: async () => true, openPage: async (url) => void d.opened.push(url) });
    d.opened.length = 0;
    await without.signIn();
    expect(without.view()).toMatchObject({ account: "signed-out", signIn: "unavailable" });
    expect(d.opened).toEqual([]);
  });

  it("opens no page when the request cannot be kept, and sends no code when it cannot be deleted", async () => {
    const d = device();
    d.store.faults.writes = 2;
    const session = d.start();
    await session.signIn();
    expect(session.view().signIn).toBe("failed");
    expect(d.opened).toEqual([]);

    d.store.faults.deletions = 2;
    await session.signIn();
    expect(session.view()).toMatchObject({ account: "signed-out", signIn: "failed" });
    expect(d.host.tokenRequests).toEqual([]);
  });

  it("ignores every address but the exact return", async () => {
    const d = device();
    const session = d.start();
    for (const url of [`${RETURN}/more?code=a&state=b`, "https://app.example.test/?code=a", "https://evil.example.test/field/sign-in/return?code=a", "exp+saas-btp-mobile://field/sign-in/return?code=a"]) {
      await session.handleReturn(url);
    }
    expect(session.view()).toMatchObject({ signIn: "idle", returns: 0 });
  });
});

describe("the session", () => {
  it("makes two refreshes asked at once one after the other, on the one chain", async () => {
    const { session, host, clock } = await signedIn();
    clock.at += 11 * MINUTE;
    const [api, identity, again] = await Promise.all([session.accessToken("api"), session.accessToken("identity"), session.accessToken("api")]);
    expect(host.maxInFlight()).toBe(1);
    // The third caller is given what the first obtained.
    expect(host.tokenRequests.map(({ grant, scope }) => [grant, scope])).toEqual([["refresh_token", null], ["refresh_token", "identity"]]);
    expect(api).toEqual({ token: expect.stringMatching(/^access-api-/) });
    expect(identity).toEqual({ token: expect.stringMatching(/^access-identity-/) });
    expect(again).toEqual(api);
  });

  it("gives the kept token without a request while it serves, and refreshes one about to expire", async () => {
    const { session, host, clock } = await signedIn();
    clock.at += 9 * MINUTE;
    await session.accessToken("api");
    expect(host.tokenRequests).toEqual([]);
    clock.at += 31_000;
    await session.accessToken("api");
    expect(host.tokenRequests).toHaveLength(1);
  });

  it("refreshes when the clock went back before the token was obtained", async () => {
    const { session, host, clock } = await signedIn();
    clock.at -= 24 * 60 * MINUTE;
    await session.accessToken("api");
    expect(host.tokenRequests).toHaveLength(1);
  });

  it("obtains the identity token with scope=identity for a person request of the application's own client", async () => {
    const { session, host, clock } = await signedIn();
    const { identity } = createClients({ apiBaseUrl: "https://api.example.test", identityBaseUrl: ORIGIN }, host.fetch, session.identityToken);
    const { response } = await readMeans({ client: identity });
    expect(response?.status).toBe(200);
    expect(host.tokenRequests).toMatchObject([{ grant: "refresh_token", scope: "identity" }]);
    // Without a token to carry, the request is not sent.
    host.endSessions();
    clock.at += 11 * MINUTE;
    const { data, error } = await readMeans({ client: identity });
    expect([data, error]).toEqual([undefined, expect.anything()]);
    expect(host.personRequests).toEqual([{ url: `${ORIGIN}/api/v1/me/means`, status: 200 }]);
  });

  it("survives a restart, and never asks for the sync scope", async () => {
    const { host, clock, start } = await signedIn();
    const restarted = start();
    clock.at += 11 * MINUTE;
    expect(await restarted.accessToken("api")).toHaveProperty("token");
    expect(await restarted.accessToken("identity")).toHaveProperty("token");
    expect(restarted.view().account).toBe("signed-in");
    expect(host.tokenRequests.map(({ scope }) => scope)).toEqual([null, "identity"]);
  });

  it("asks to sign in again once the host refuses the refresh, and keeps nothing", async () => {
    const { session, host, clock, store, start } = await signedIn();
    host.endSessions();
    clock.at += 11 * MINUTE;
    expect(await session.accessToken("api")).toEqual({ none: "signed-out" });
    expect(session.view()).toMatchObject({ account: "signed-out", signIn: "ended" });
    expect([...store.values.keys()]).toEqual(["handled-return"]);
    expect(host.tokenRequests).toHaveLength(1);
    await start().accessToken("api");
    expect(host.tokenRequests).toHaveLength(1);
  });

  it("keeps the session on a fault of the host, invalid_grant in its body included", async () => {
    const { session, host, clock, store } = await signedIn();
    clock.at += 11 * MINUTE;
    const kept = store.values.get("session");
    host.interceptors.push(() => new Response('{"error":"invalid_grant"}', { status: 500 }));
    expect(await session.accessToken("api")).toEqual({ none: "unavailable" });
    host.interceptors.push(() => new Response('{"error":"invalid_client"}', { status: 401 }));
    expect(await session.accessToken("api")).toEqual({ none: "unavailable" });
    expect(store.values.get("session")).toBe(kept);
    expect(session.view().account).toBe("signed-in");
    expect(await session.accessToken("api")).toHaveProperty("token");
  });

  it("changes nothing in the record on an answer without its fields", async () => {
    const { session, host, clock, store } = await signedIn();
    clock.at += 11 * MINUTE;
    const kept = store.values.get("session");
    const whole = { access_token: "a", token_type: "Bearer", expires_in: 600, refresh_token: "r" };
    for (const change of [{ access_token: undefined }, { access_token: 1 }, { token_type: undefined }, { token_type: "mac" }, { expires_in: undefined }, { expires_in: "600" }, { refresh_token: 1 }, { refresh_token: undefined }]) {
      const answer = () => new Response(JSON.stringify({ ...whole, ...change }), { status: 200 });
      host.interceptors.push(answer, answer);
      expect(await session.accessToken("api")).toEqual({ none: "unavailable" });
      expect(store.values.get("session")).toBe(kept);
    }
    expect(session.view().account).toBe("signed-in");
  });

  it("asks once more when the answer leaves out the next token of the chain", async () => {
    const { session, host, clock, store } = await signedIn({ leewayMs: 30_000 });
    clock.at += 11 * MINUTE;
    host.interceptors.push(async (proceed) => {
      const { refresh_token: _left, ...rest } = await proceed().json();
      return new Response(JSON.stringify(rest), { status: 200 });
    });
    expect(await session.accessToken("api")).toHaveProperty("token");
    expect(host.tokenRequests).toHaveLength(2);
    expect(JSON.parse(store.values.get("session")!).refreshToken).toBe(host.issued.at(-1));
    clock.at += 11 * MINUTE;
    expect(await session.accessToken("api")).toHaveProperty("token");
  });

  it("BP002_AC_07_a_person_request_does_not_leave_offline_though_its_token_serves", async () => {
    const { session, host, network } = await signedIn();
    const { identity } = createClients({ apiBaseUrl: "https://api.example.test", identityBaseUrl: ORIGIN }, host.fetch, session.identityToken);
    await readMeans({ client: identity });
    expect(host.personRequests).toHaveLength(1);
    host.tokenRequests.length = 0;
    network.connected = false;
    expect((await readMeans({ client: identity })).error).toBeDefined();
    expect(host.personRequests).toHaveLength(1);
    expect(host.tokenRequests).toEqual([]);
    expect(session.view().account).toBe("signed-in");
  });

  it("gives an anonymous operation of the identity host no token, and asks for none", async () => {
    const d = device();
    const session = d.start();
    const { identity } = createClients({ apiBaseUrl: "https://api.example.test", identityBaseUrl: ORIGIN }, d.host.fetch, session.identityToken);
    await readOperator({ client: identity });
    expect(d.host.personRequests).toHaveLength(1);
    expect(d.host.tokenRequests).toEqual([]);
  });

  it("sends nothing it kept to another identity host than the one that issued it", async () => {
    const { store, clock, host } = await signedIn();
    store.values.set("pending-sign-in", JSON.stringify([{ host: ORIGIN, state: "s".repeat(64), verifier: "v", startedAt: clock.at }]));
    clock.at += 11 * MINUTE;
    const sent: string[] = [];
    const elsewhere = (identityBaseUrl: string, signInReturnUrl?: string) =>
      createSession({
        config: { identityBaseUrl, signInReturnUrl },
        store,
        now: () => clock.at,
        isConnected: async () => true,
        fetch: (async (input: RequestInfo | URL) => {
          sent.push(String(input));
          return new Response("{}", { status: 500 });
        }) as typeof fetch,
      });
    const local = elsewhere("http://127.0.0.1:5081");
    expect(await local.accessToken("api")).toEqual({ none: "signed-out" });
    const other = elsewhere("https://other.example.test", RETURN);
    await other.handleReturn(`${RETURN}?code=c&state=${"s".repeat(64)}`);
    expect(other.view()).toMatchObject({ account: "signed-out", signIn: "stale" });
    expect(sent).toEqual([]);
    // Started again with its own host, the session is still there.
    const again = createSession({ config: { identityBaseUrl: ORIGIN }, store, now: () => clock.at, isConnected: async () => true, fetch: host.fetch });
    expect(await again.accessToken("api")).toHaveProperty("token");
  });

  it("asks once more when the answer is lost after the host rotated the token", async () => {
    const { session, host, clock, store, start } = await signedIn({ leewayMs: 30_000 });
    clock.at += 11 * MINUTE;
    host.interceptors.push((proceed) => {
      proceed();
      throw new TypeError("Network request failed");
    });
    expect(await session.accessToken("api")).toHaveProperty("token");
    expect(host.tokenRequests).toHaveLength(2);
    // The chain goes on from the answer that came.
    clock.at += 11 * MINUTE;
    expect(await start().accessToken("api")).toHaveProperty("token");
    expect(store.values.has("session")).toBe(true);
  });

  it("makes two requests at most, and keeps the record when no answer comes", async () => {
    const { session, host, clock, store } = await signedIn();
    clock.at += 11 * MINUTE;
    const kept = store.values.get("session");
    const lost = () => Promise.reject(new TypeError("Network request failed"));
    host.interceptors.push(lost, lost);
    expect(await session.accessToken("api")).toEqual({ none: "unavailable" });
    expect(host.tokenRequests).toHaveLength(2);
    expect(store.values.get("session")).toBe(kept);
    expect(session.view().account).toBe("signed-in");
  });

  it("asks no more once its time has passed, or once the network is gone", async () => {
    const { session, host, clock, network, store } = await signedIn();
    clock.at += 11 * MINUTE;
    const kept = store.values.get("session");
    // The system held the application back between the two.
    host.interceptors.push(() => {
      clock.at += 25_000;
      throw new TypeError("Network request failed");
    });
    expect(await session.accessToken("api")).toEqual({ none: "unavailable" });
    expect(host.tokenRequests).toHaveLength(1);
    host.interceptors.push(() => {
      network.connected = false;
      throw new TypeError("Network request failed");
    });
    expect(await session.accessToken("api")).toEqual({ none: "unavailable" });
    expect(host.tokenRequests).toHaveLength(2);
    expect(store.values.get("session")).toBe(kept);
  });

  it("ends a request at its limit before it sends the next, and ignores its late answer", async () => {
    const { session, host, clock, store } = await signedIn({ leewayMs: 30_000 });
    clock.at += 11 * MINUTE;
    jest.useFakeTimers();
    let answerLate!: (response: Response) => void;
    host.interceptors.push(() => new Promise((resolve) => (answerLate = resolve)));
    let firstAborted: boolean | undefined;
    host.interceptors.push((proceed) => {
      firstAborted = host.tokenRequests[0].signal?.aborted;
      return proceed();
    });
    const asked = session.accessToken("api");
    await jest.advanceTimersByTimeAsync(9_900);
    expect(host.tokenRequests).toHaveLength(1);
    await jest.advanceTimersByTimeAsync(200);
    expect(await asked).toHaveProperty("token");
    expect(firstAborted).toBe(true);
    expect(host.tokenRequests).toHaveLength(2);
    const kept = store.values.get("session");
    answerLate(new Response(JSON.stringify({ access_token: "late", token_type: "Bearer", expires_in: 600, refresh_token: "late" }), { status: 200 }));
    await jest.advanceTimersByTimeAsync(100);
    expect(store.values.get("session")).toBe(kept);
  });

  it("BP002_AC_07_a_signed_in_person_stays_signed_in_offline_and_nothing_is_sent", async () => {
    const { session, host, clock, network } = await signedIn();
    network.connected = false;
    clock.at += 9.8 * MINUTE;
    // Still valid, though close to its end.
    expect(await session.accessToken("api")).toHaveProperty("token");
    clock.at += 24 * 60 * MINUTE;
    expect(await session.accessToken("api")).toEqual({ none: "unavailable" });
    expect(session.view()).toMatchObject({ account: "signed-in", signIn: "idle" });
    network.connected = true;
    expect(host.tokenRequests).toEqual([]);
    expect(await session.accessToken("api")).toHaveProperty("token");
  });

  it("goes on from memory when the new tokens cannot be written, and writes them later", async () => {
    const { session, host, clock, store, start } = await signedIn();
    clock.at += 11 * MINUTE;
    store.faults.writes = 2;
    expect(await session.accessToken("api")).toHaveProperty("token");
    // The former token is never sent again: the strict host would end the session.
    clock.at += 11 * MINUTE;
    store.faults.writes = 4;
    expect(await session.accessToken("identity")).toHaveProperty("token");
    expect(session.view().account).toBe("signed-in");
    store.faults.writes = 0;
    await session.save();
    clock.at += 11 * MINUTE;
    expect(await start().accessToken("api")).toHaveProperty("token");
    expect(host.tokenRequests).toHaveLength(3);
  });

  it("signs in though the record cannot be written at once", async () => {
    const d = device();
    const session = d.start();
    d.page.visit = (url) => {
      d.store.faults.writes = 2;
      return session.handleReturn(d.host.authorize(url));
    };
    await session.signIn();
    expect(session.view().account).toBe("signed-in");
    await session.save();
    expect(d.store.values.has("session")).toBe(true);
  });

  it("is a person not signed in when the record cannot be read, never an endless wait", async () => {
    const { store, start } = await signedIn();
    store.faults.reads = 1;
    expect(await start().accessToken("api")).toHaveProperty("token");
    // A store that refuses twice may hold a session: it is read again at the next need, and not replaced.
    store.faults.reads = 2;
    const unreadable = start();
    expect(await unreadable.accessToken("api")).toEqual({ none: "unavailable" });
    expect(unreadable.view().account).toBe("signed-out");
    expect(await unreadable.accessToken("api")).toHaveProperty("token");
    expect(unreadable.view().account).toBe("signed-in");
    for (const value of ["", "{", "null", "[]", '{"refreshToken":1}', '{"refreshToken":"r","api":{"value":"a"}}']) {
      store.values.set("session", value);
      const session = start();
      expect(await session.accessToken("api")).toEqual({ none: "signed-out" });
      expect(session.view().account).toBe("signed-out");
    }
  });

  it("tells its watchers of each change", async () => {
    const d = device();
    const session = d.start();
    const seen: string[] = [];
    const stop = session.subscribe(() => seen.push(`${session.view().account} ${session.view().signIn}`));
    await session.signIn();
    stop();
    expect(seen).toContain("signed-out busy");
    expect(seen.at(-1)).toBe("signed-in idle");
  });
});

it("puts no token, code or verifier in a log, an error or a view", async () => {
  const d = device();
  const session = d.start();
  const verifiers: string[] = [];
  d.page.visit = async (url, s) => {
    verifiers.push(JSON.parse(d.store.values.get("pending-sign-in")!).at(-1).verifier);
    await s.handleReturn(d.host.authorize(url));
  };
  // An answer that names a secret where an error code is expected, and errors that carry one.
  d.host.interceptors.push(() => new Response(JSON.stringify({ error: d.host.issued[0] }), { status: 400 }));
  await session.signIn();
  // A secret made as an error code is.
  const shaped = "a_secret_shaped_as_an_error";
  d.host.interceptors.push(() => new Response(JSON.stringify({ error: shaped }), { status: 400 }));
  await session.signIn();
  await session.signIn();
  d.clock.at += 11 * MINUTE;
  d.host.interceptors.push(
    () => Promise.reject(new Error(`failed with ${d.host.issued.join(" ")}`)),
    () => new Response(d.host.issued.join(" "), { status: 502 }),
  );
  await session.accessToken("api");
  d.host.endSessions();
  await session.accessToken("api");
  const shown = `${everythingLogged()} ${JSON.stringify(session.view())}`;
  expect(shown).toContain("invalid_grant");
  expect(verifiers).toHaveLength(3);
  for (const secret of [...d.host.issued, ...verifiers, shaped]) expect(shown).not.toContain(secret);
});
