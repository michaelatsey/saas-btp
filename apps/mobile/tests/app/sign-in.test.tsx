import NetInfo from "@react-native-community/netinfo";
import { act, fireEvent, render, screen, userEvent } from "@testing-library/react-native";
import { ExpoRoot, router } from "expo-router";
import * as SecureStore from "expo-secure-store";
import * as WebBrowser from "expo-web-browser";

import * as nativeIntent from "@/app/+native-intent";
import * as notFound from "@/app/+not-found";
import * as layout from "@/app/_layout";
import * as index from "@/app/index";
import * as signIn from "@/app/sign-in";
import * as signInScreen from "@/features/access-platform/SignInScreen";

import { type Intent, LAUNCHER, link, startProcess } from "../android-links";
import { createFakeIdentityHost } from "../fake-identity-host";
import { generatedActivity } from "../generated-activity";

// The sign-in's return through the real routes: the platform's links given as Android and React Native
// give them to the activity a build gets (tests/android-links.ts), the router's own reading of them, and
// the session's.
const mockConfig = {
  apiBaseUrl: "https://api.example.test",
  identityBaseUrl: "https://identity.example.test",
  signInReturnUrl: "https://app.example.test/field/sign-in/return",
};
jest.mock("@/config/runtime-config", () => ({ ...jest.requireActual("@/config/runtime-config"), readRuntimeConfig: () => mockConfig }));
jest.mock("expo-web-browser", () => ({ openAuthSessionAsync: jest.fn() }));
// The router's test library is not used here, and expo-linking refuses a URL without a scheme.
jest.mock("expo-linking", () => ({ ...jest.requireActual("expo-linking"), createURL: () => "/" }));

const RETURN = mockConfig.signInReturnUrl;
/** A return of no request of this device. */
const REFUSED = `${RETURN}?code=forged-code-value&state=forged-state-value`;
const ROUTES: Record<string, unknown> = {
  "./_layout.tsx": layout,
  "./index.tsx": index,
  "./sign-in.tsx": signIn,
  "./+not-found.tsx": notFound,
  "./+native-intent.ts": nativeIntent,
};
const context = Object.assign((id: string) => ROUTES[id], { keys: () => Object.keys(ROUTES), resolve: (id: string) => id, id: "src/app" });

const CLOSED = "La connexion n’a pas abouti. Réessayez.";
const OFFLINE = "La connexion à votre compte demande du réseau. Réessayez une fois connecté.";
/** A message comes up to 500 ms after its problem, which a late opening link delays too. */
const SLOW = { timeout: 3_000 };
const STALE = "Cette demande de connexion n’est plus valable. Recommencez.";
const openPage = jest.mocked(WebBrowser.openAuthSessionAsync);
let host: ReturnType<typeof createFakeIdentityHost>;
/** The bodies sent to the identity host. */
let sent: string[];
let activity: string;
let android: ReturnType<typeof startProcess>;

beforeAll(() => {
  activity = generatedActivity();
}, 70_000);

beforeEach(async () => {
  host = createFakeIdentityHost({ origin: mockConfig.identityBaseUrl, redirectUri: RETURN });
  sent = [];
  global.fetch = ((input: RequestInfo, init?: RequestInit) => {
    if (!String(input).startsWith(mockConfig.identityBaseUrl)) return Promise.reject(new TypeError("Network request failed"));
    sent.push(String(init?.body));
    return host.fetch(input, init);
  }) as typeof fetch;
  for (const key of ["session", "pending-sign-in", "handled-return"]) await SecureStore.deleteItemAsync(key);
  openPage.mockReset().mockResolvedValue({ type: WebBrowser.WebBrowserResultType?.DISMISS ?? "dismiss" } as never);
});
afterEach(() => jest.restoreAllMocks());

/** The application's JavaScript runs, in the process Android started last. */
async function run() {
  android.reactReady();
  await render(<ExpoRoot context={context as unknown as Parameters<typeof ExpoRoot>[0]["context"]} />);
}
/** Android starts the application with this intent, then its JavaScript runs. */
async function start(intent: Intent, afterMs = 0) {
  android = startProcess(activity, intent);
  android.answerAfter(afterMs);
  await run();
}
const arrive = (url: string) => android.newIntent(link(url));
/** Waits until an opening link answered after 400 ms has been handled too, in this test and not in the next. */
const openingLinkRead = () => act(async () => new Promise((resolve) => setTimeout(resolve, 600)));

/** The person asks for the sign-in pages, from the first screen, and comes back without a return. */
async function leavePages(): Promise<string> {
  openPage.mockClear();
  await start(LAUNCHER);
  await fireEvent.press(await screen.findByRole("button", { name: "Se connecter" }));
  await screen.findByRole("heading", { name: "Se connecter" });
  await fireEvent.press(screen.getByRole("button", { name: "Se connecter" }));
  // The screen waits a second for a return that follows the application's own.
  await screen.findByText(CLOSED, undefined, SLOW);
  await screen.unmount();
  return host.authorize(openPage.mock.calls[0][0]);
}

/** Nothing of the return is in the router: its address, its parameters, its state. */
function expectNoParameterIn(url: string) {
  const { code, state } = Object.fromEntries(new URL(url).searchParams);
  const known = JSON.stringify([router, jest.requireActual("expo-router/build/global-state/navigationRef").navigationRef.getRootState()]);
  for (const secret of [code, state]) if (secret) expect(known).not.toContain(secret);
  expect(known).not.toContain("field/sign-in/return");
}

it("goes from the first screen to the sign-in pages and back, signed in", async () => {
  await start(LAUNCHER);
  expect(await screen.findByText("Non connecté")).toBeOnTheScreen();
  await fireEvent.press(screen.getByRole("button", { name: "Se connecter" }));
  expect(await screen.findByRole("heading", { name: "Se connecter" })).toBeOnTheScreen();

  let leave!: (result: { type: "dismiss" }) => void;
  openPage.mockImplementation((() => new Promise((resolve) => (leave = resolve))) as never);
  await fireEvent.press(screen.getByRole("button", { name: "Se connecter" }));
  expect(openPage).toHaveBeenCalledWith(expect.stringContaining("https://identity.example.test/connect/authorize?"), RETURN);
  const url = host.authorize(openPage.mock.calls[0][0]);
  // Android brings the application back, then gives it the link.
  await act(async () => leave({ type: "dismiss" }));
  await arrive(url);

  expect(await screen.findByText("Connecté")).toBeOnTheScreen();
  expect(screen.getAllByRole("heading", { name: "Bienvenue" })).toHaveLength(1);
  expect(router.canGoBack()).toBe(false);
  expectNoParameterIn(url);
  expect(host.tokenRequests).toHaveLength(1);
});

it("completes at its start the sign-in of an application that ended", async () => {
  const url = await leavePages();
  await start(link(url));
  expect(await screen.findByText("Connecté")).toBeOnTheScreen();
  expect(router.canGoBack()).toBe(false);
  expectNoParameterIn(url);
  expect(host.tokenRequests).toHaveLength(1);
});

it("completes one exchange of a link given at the start and again", async () => {
  const url = await leavePages();
  await start(link(url));
  expect(await screen.findByText("Connecté")).toBeOnTheScreen();
  await arrive(url);
  expect(screen.getByText("Connecté")).toBeOnTheScreen();
  expect(screen.getAllByRole("heading", { name: "Bienvenue" })).toHaveLength(1);
  expect(host.tokenRequests).toHaveLength(1);
});

it.each([
  ["no request waiting", 0],
  // The router stops waiting for the opening link after 150 ms, and starts on the first screen.
  ["no request waiting, the link read too late for the router", 400],
])("says what to do next on a return with %s", async (_name, afterMs) => {
  const url = `${RETURN}?code=forged-code-value&state=forged-state-value`;
  await start(link(url), afterMs);
  expect(await screen.findByText(STALE, undefined, SLOW)).toBeOnTheScreen();
  expect(screen.getByRole("button", { name: "Se connecter" })).toBeEnabled();
  expectNoParameterIn(url);
  expect(host.tokenRequests).toEqual([]);
});

it("handles the pending request's return, then a wrong state's, read too late for the router", async () => {
  const url = await leavePages();
  await start(link(url.replace(/state=[^&]*/, "state=another-state-value")), 400);
  expect(await screen.findByText(STALE, undefined, SLOW)).toBeOnTheScreen();
  expect(host.tokenRequests).toEqual([]);
  await screen.unmount();

  await start(link(url), 400);
  expect(await screen.findByText("Connecté")).toBeOnTheScreen();
});

it("shows one sign-in screen when a refused return arrives while it is open, and goes home from it", async () => {
  await start(LAUNCHER);
  // The layout, and with it the session's listening, starts once the router has read its opening link.
  expect(await screen.findByText("Non connecté")).toBeOnTheScreen();
  await arrive(`${RETURN}?code=forged-code-value&state=forged-state-value`);
  expect(await screen.findByText(STALE, undefined, SLOW)).toBeOnTheScreen();
  await arrive(`${RETURN}?code=forged-code-value&state=other-state-value`);
  expect(screen.getAllByRole("heading", { name: "Se connecter" })).toHaveLength(1);
  await fireEvent.press(screen.getByRole("button", { name: "Revenir à l’accueil" }));
  expect(await screen.findByRole("heading", { name: "Bienvenue" })).toBeOnTheScreen();
  expect(router.canGoBack()).toBe(false);
});

describe("a link that comes while the application is starting", () => {
  it.each([
    ["before the React context is ready", false],
    ["before the session listens", true],
  ])("signs in the person whose application Android restored, the link given %s", async (_name, ready) => {
    const url = await leavePages();
    // The task is restored with the intent that first opened it; the return follows.
    android = startProcess(activity, LAUNCHER);
    if (ready) android.reactReady();
    await arrive(url);
    await run();
    expect(await screen.findByText("Connecté")).toBeOnTheScreen();
    expectNoParameterIn(url);
    await arrive(url);
    expect(host.tokenRequests).toHaveLength(1);
  });

  it("keeps the return that started the application when an intent without a link follows", async () => {
    const url = await leavePages();
    android = startProcess(activity, link(url));
    await android.newIntent(LAUNCHER);
    await run();
    expect(await screen.findByText("Connecté")).toBeOnTheScreen();
    expect(host.tokenRequests).toHaveLength(1);
  });

  // The activity holds one link, the last one: React Native cannot give the session the one it replaced.
  it("handles the last of two returns given before the React context is ready", async () => {
    const first = await leavePages();
    const last = await leavePages();
    android = startProcess(activity, LAUNCHER);
    await arrive(first);
    await arrive(last);
    await run();
    expect(await screen.findByText("Connecté")).toBeOnTheScreen();
    expect(host.tokenRequests).toHaveLength(1);
    const codeOf = (url: string) => new URL(url).searchParams.get("code")!;
    expect(sent.filter((body) => body.includes(codeOf(last)))).toHaveLength(1);
    expect(sent.filter((body) => body.includes(codeOf(first)))).toEqual([]);
  });

  it("leaves the request of a return replaced in the activity to that return, given again", async () => {
    const url = await leavePages();
    android = startProcess(activity, LAUNCHER);
    await arrive(url);
    await arrive(REFUSED);
    await run();
    expect(await screen.findByText(STALE, undefined, SLOW)).toBeOnTheScreen();
    expect(host.tokenRequests).toEqual([]);
    await arrive(url);
    expect(await screen.findByText("Connecté")).toBeOnTheScreen();
    expect(host.tokenRequests).toHaveLength(1);
  });

  it.each([
    ["a valid return, then a refused one", (url: string) => [url, REFUSED]],
    ["a refused return, then a valid one", (url: string) => [REFUSED, url]],
  ])("signs in with one exchange when the session is given %s", async (_name, links) => {
    const url = await leavePages();
    android = startProcess(activity, LAUNCHER);
    android.answerAfter(400);
    android.reactReady();
    // The events reach JavaScript once the session listens, before the opening link is read.
    android.hold();
    for (const each of links(url)) await arrive(each);
    await run();
    expect(await screen.findByText("Non connecté")).toBeOnTheScreen();
    await android.release();
    expect(await screen.findByText("Connecté", undefined, SLOW)).toBeOnTheScreen();
    await openingLinkRead();
    expect(screen.getByText("Connecté")).toBeOnTheScreen();
    expect(host.tokenRequests).toHaveLength(1);
  });

  it("handles a valid return whose event comes after the opening link, refused, was read", async () => {
    const url = await leavePages();
    android = startProcess(activity, LAUNCHER);
    android.reactReady();
    android.hold();
    await arrive(url);
    await arrive(REFUSED);
    await run();
    expect(await screen.findByText(STALE, undefined, SLOW)).toBeOnTheScreen();
    expect(host.tokenRequests).toEqual([]);
    await android.release();
    expect(await screen.findByText("Connecté")).toBeOnTheScreen();
    expect(host.tokenRequests).toHaveLength(1);
  });
});

describe("a return that comes once the session listens, the opening link not read yet", () => {
  const OLD = `${RETURN}?code=old-code-value&state=old-state-value`;

  it("signs in when the application was opened by a link of another sign-in", async () => {
    const url = await leavePages();
    await start(link(OLD), 400);
    expect(await screen.findByText("Non connecté")).toBeOnTheScreen();
    await arrive(url);
    expect(await screen.findByText("Connecté", undefined, SLOW)).toBeOnTheScreen();
    await openingLinkRead();
    expect(screen.getByText("Connecté")).toBeOnTheScreen();
    expect(host.tokenRequests).toHaveLength(1);
  });

  it("signs in when a link already handled, which opened the application, is given again after it", async () => {
    const url = await leavePages();
    await start(link(OLD));
    expect(await screen.findByText(STALE, undefined, SLOW)).toBeOnTheScreen();
    await screen.unmount();

    await start(link(OLD), 400);
    expect(await screen.findByText("Non connecté")).toBeOnTheScreen();
    await arrive(url);
    await arrive(OLD);
    expect(await screen.findByText("Connecté", undefined, SLOW)).toBeOnTheScreen();
    await openingLinkRead();
    expect(screen.getByText("Connecté")).toBeOnTheScreen();
    expect(host.tokenRequests).toHaveLength(1);
  });
});

describe("the message of a sign-in that did not go through", () => {
  const region = () => screen.getByTestId("sign-in-message-region");
  /** Every region drawn, by its native view, with the exact texts it held one after the other. */
  function watchRegions() {
    const seen = new Map<unknown, string[]>();
    return {
      look() {
        const view = region();
        const texts = seen.get(view) ?? seen.set(view, []).get(view)!;
        const text = screen.queryByTestId("sign-in-message-text")?.props.children ?? "";
        if (texts.at(-1) !== text) texts.push(text);
      },
      texts: () => [...seen.values()],
    };
  }
  const advance = (ms: number) => act(async () => jest.advanceTimersByTimeAsync(ms));
  const action = () => screen.getByRole("button", { name: "Se connecter" });
  const refused = (state: string) => `${RETURN}?code=forged-code-value&state=${state}`;

  /** The sign-in screen, at rest for longer than a region needs. */
  async function openScreen() {
    await start(LAUNCHER);
    await fireEvent.press(await screen.findByRole("button", { name: "Se connecter" }));
    await screen.findByRole("heading", { name: "Se connecter" });
    jest.useFakeTimers();
    await advance(1_000);
  }
  afterEach(() => jest.useRealTimers());

  it("is given once for each of two attempts that fail the same way, the second as soon as the action allows it", async () => {
    await openScreen();
    // Each attempt reads the connection once, and stops there without one.
    const readConnection = jest.mocked(NetInfo.fetch).mockClear();
    for (let i = 0; i < 2; i++) readConnection.mockResolvedValueOnce({ isConnected: false } as never);
    const attempts = () => readConnection.mock.calls.length;
    const user = userEvent.setup({ advanceTimers: jest.advanceTimersByTimeAsync });
    const regions = watchRegions();

    await fireEvent.press(action());
    await advance(100);
    regions.look();
    expect(attempts()).toBe(1);
    expect(screen.queryByText(OFFLINE)).toBeNull();
    expect(action()).toBeBusy();
    await user.press(action());
    expect(attempts()).toBe(1);
    await advance(500);
    regions.look();
    expect(screen.getAllByText(OFFLINE)).toHaveLength(1);
    expect(action()).not.toBeBusy();

    await user.press(action());
    await advance(0);
    regions.look();
    expect(attempts()).toBe(2);
    expect(screen.queryByText(OFFLINE)).toBeNull();
    await advance(500);
    regions.look();
    expect(screen.getAllByText(OFFLINE)).toHaveLength(1);

    const [first, second, ...others] = regions.texts();
    expect(others).toEqual([]);
    for (const texts of [first, second]) expect(texts).toEqual(["", expect.stringContaining(OFFLINE)]);
    // TalkBack drops a text equal to one it is speaking.
    expect(first[1]).not.toBe(second[1]);
    expect(first[1].trim()).toBe(second[1].trim());
  });

  it("is given once for each of two refused returns", async () => {
    await openScreen();
    const regions = watchRegions();
    for (const state of ["one-state-value", "other-state-value"]) {
      await arrive(refused(state));
      await advance(100);
      regions.look();
      await advance(500);
      regions.look();
      expect(screen.getAllByText(STALE)).toHaveLength(1);
    }
    expect(regions.texts()).toEqual([
      ["", expect.stringContaining(STALE)],
      ["", expect.stringContaining(STALE)],
    ]);
  });

  it("is the last return's alone when it replaces one whose message waits, the work between them never drawn", async () => {
    const drawn = jest.spyOn(signInScreen, "SignInScreen");
    await openScreen();
    const regions = watchRegions();
    await arrive(refused("one-state-value"));
    await advance(300);
    regions.look();
    expect(screen.queryByText(STALE)).toBeNull();
    // React draws nothing before the act ends, and the second return has ended by then.
    drawn.mockClear();
    await act(async () => {
      await arrive(refused("other-state-value"));
      await jest.advanceTimersByTimeAsync(0);
    });
    expect(new Set(drawn.mock.calls.map(([{ state, returns }]) => `${state} ${returns}`))).toEqual(new Set(["stale 2"]));
    regions.look();
    await advance(300);
    regions.look();
    // The first region's time is over, the second's is not.
    expect(screen.queryByText(STALE)).toBeNull();
    expect(action()).toBeBusy();
    await advance(200);
    regions.look();
    expect(regions.texts()).toEqual([[""], ["", expect.stringContaining(STALE)]]);
    expect(action()).not.toBeBusy();
  });
});

describe("+native-intent", () => {
  it("rewrites the return, and that alone", () => {
    const rewrite = (path: string) => nativeIntent.redirectSystemPath({ path, initial: true });
    expect(rewrite(`${RETURN}?code=a&state=b`)).toBe("/sign-in");
    for (const other of ["/", "/sign-in", "exp+saas-btp-mobile://nowhere", `${RETURN}/more`, ""]) expect(rewrite(other)).toBe(other);
  });
});
