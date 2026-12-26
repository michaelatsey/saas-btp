import { act, fireEvent, render, screen } from "@testing-library/react-native";
import { ExpoRoot, router } from "expo-router";
import * as SecureStore from "expo-secure-store";
import * as WebBrowser from "expo-web-browser";
import { Linking } from "react-native";

import * as nativeIntent from "@/app/+native-intent";
import * as notFound from "@/app/+not-found";
import * as layout from "@/app/_layout";
import * as index from "@/app/index";
import * as signIn from "@/app/sign-in";

import { createFakeIdentityHost } from "../fake-identity-host";

// The sign-in's return through the real routes: the platform's links given to React Native's Linking,
// as Android gives them, the router's own reading of them, and the session's.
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
const ROUTES: Record<string, unknown> = {
  "./_layout.tsx": layout,
  "./index.tsx": index,
  "./sign-in.tsx": signIn,
  "./+not-found.tsx": notFound,
  "./+native-intent.ts": nativeIntent,
};
const context = Object.assign((id: string) => ROUTES[id], { keys: () => Object.keys(ROUTES), resolve: (id: string) => id, id: "src/app" });

const STALE = "Cette demande de connexion n’est plus valable. Recommencez.";
const openPage = jest.mocked(WebBrowser.openAuthSessionAsync);
let host: ReturnType<typeof createFakeIdentityHost>;
let listeners: Set<(event: { url: string }) => void>;

beforeEach(async () => {
  host = createFakeIdentityHost({ origin: mockConfig.identityBaseUrl, redirectUri: RETURN });
  global.fetch = ((input: RequestInfo, init?: RequestInit) =>
    String(input).startsWith(mockConfig.identityBaseUrl) ? host.fetch(input, init) : Promise.reject(new TypeError("Network request failed"))) as typeof fetch;
  for (const key of ["session", "pending-sign-in", "handled-return"]) await SecureStore.deleteItemAsync(key);
  listeners = new Set();
  jest.spyOn(Linking, "addEventListener").mockImplementation((_, listener) => {
    listeners.add(listener);
    return { remove: () => listeners.delete(listener) } as unknown as ReturnType<typeof Linking.addEventListener>;
  });
  openPage.mockReset().mockResolvedValue({ type: WebBrowser.WebBrowserResultType?.DISMISS ?? "dismiss" } as never);
});
afterEach(() => jest.restoreAllMocks());

async function start(url: string | null, afterMs = 0) {
  jest.spyOn(Linking, "getInitialURL").mockImplementation(() => new Promise((resolve) => setTimeout(() => resolve(url), afterMs)));
  await render(<ExpoRoot context={context as unknown as Parameters<typeof ExpoRoot>[0]["context"]} />);
}
const arrive = (url: string) => act(async () => listeners.forEach((listener) => listener({ url })));

/** A request made by an application that ended since: its return comes to a new one. */
async function pendingReturn(): Promise<string> {
  await start(null);
  await fireEvent.press(await screen.findByRole("button", { name: "Se connecter" }));
  await screen.findByRole("heading", { name: "Se connecter" });
  await fireEvent.press(screen.getByRole("button", { name: "Se connecter" }));
  // The screen waits a second for a return that follows the application's own.
  await screen.findByText("La connexion n’a pas abouti. Réessayez.", undefined, { timeout: 3_000 });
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
  await start(null);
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
});

it("completes at its start the sign-in of an application that ended", async () => {
  const url = await pendingReturn();
  await start(url);
  expect(await screen.findByText("Connecté")).toBeOnTheScreen();
  expect(router.canGoBack()).toBe(false);
  expectNoParameterIn(url);
  expect(host.tokenRequests).toHaveLength(1);
});

it("completes one exchange of a link given at the start and again", async () => {
  const url = await pendingReturn();
  await start(url);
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
  await start(url, afterMs);
  expect(await screen.findByText(STALE)).toBeOnTheScreen();
  expect(screen.getByRole("button", { name: "Se connecter" })).toBeEnabled();
  expectNoParameterIn(url);
  expect(host.tokenRequests).toEqual([]);
});

it("handles the pending request's return, then a wrong state's, read too late for the router", async () => {
  const url = await pendingReturn();
  await start(url.replace(/state=[^&]*/, "state=another-state-value"), 400);
  expect(await screen.findByText(STALE)).toBeOnTheScreen();
  expect(host.tokenRequests).toEqual([]);
  await screen.unmount();

  await start(url, 400);
  expect(await screen.findByText("Connecté")).toBeOnTheScreen();
});

it("shows one sign-in screen when a refused return arrives while it is open, and goes home from it", async () => {
  await start(null);
  // The layout, and with it the session's listening, starts once the router has read its opening link.
  expect(await screen.findByText("Non connecté")).toBeOnTheScreen();
  await arrive(`${RETURN}?code=forged-code-value&state=forged-state-value`);
  expect(await screen.findByText(STALE)).toBeOnTheScreen();
  await arrive(`${RETURN}?code=forged-code-value&state=other-state-value`);
  expect(screen.getAllByRole("heading", { name: "Se connecter" })).toHaveLength(1);
  await fireEvent.press(screen.getByRole("button", { name: "Revenir à l’accueil" }));
  expect(await screen.findByRole("heading", { name: "Bienvenue" })).toBeOnTheScreen();
  expect(router.canGoBack()).toBe(false);
});

describe("+native-intent", () => {
  it("rewrites the return, and that alone", () => {
    const rewrite = (path: string) => nativeIntent.redirectSystemPath({ path, initial: true });
    expect(rewrite(`${RETURN}?code=a&state=b`)).toBe("/sign-in");
    for (const other of ["/", "/sign-in", "exp+saas-btp-mobile://nowhere", `${RETURN}/more`, ""]) expect(rewrite(other)).toBe(other);
  });
});
