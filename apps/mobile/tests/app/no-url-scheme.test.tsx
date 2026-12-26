import { act, render, screen } from "@testing-library/react-native";
import * as Linking from "expo-linking";
import { ExpoRoot, router } from "expo-router";
import { Linking as PlatformLinking } from "react-native";

import * as nativeIntent from "@/app/+native-intent";
import * as notFound from "@/app/+not-found";
import * as layout from "@/app/_layout";
import * as index from "@/app/index";
import * as signIn from "@/app/sign-in";

// The application declares no URL scheme and turns the router's debugging route off (ADR-ARCH-069
// decision 1). In a release build expo-linking throws when asked for a URL without a scheme: the
// router must start all the same. Here the Android code of the router and of expo-linking run as in a
// release build: __DEV__ false, and the staging config as Expo CLI resolves it from app.config.ts.
jest.mock("expo-constants", () => {
  const { execFileSync } = jest.requireActual("node:child_process");
  const env = {
    ...process.env,
    EXPO_NO_DOTENV: "1",
    APP_VARIANT: "staging",
    API_BASE_URL: "https://api.example.test",
    IDENTITY_BASE_URL: "https://identity.example.test",
    WEB_BASE_URL: "https://app.example.test",
    EAS_PROJECT_ID: "00000000-0000-0000-0000-000000000000",
  };
  const resolved = execFileSync("expo", ["config", "--type", "public", "--json"], { cwd: process.cwd(), env, encoding: "utf8" });
  return {
    __esModule: true,
    ExecutionEnvironment: jest.requireActual("expo-constants").ExecutionEnvironment,
    default: { executionEnvironment: "bare", expoConfig: JSON.parse(resolved) },
  };
});

jest.mock("expo-linking", () => {
  const actual = jest.requireActual("expo-linking");
  return { ...actual, createURL: jest.fn(actual.createURL) };
});

const ROUTES: Record<string, unknown> = { "./_layout.tsx": layout, "./index.tsx": index, "./sign-in.tsx": signIn, "./+not-found.tsx": notFound, "./+native-intent.ts": nativeIntent };
const context = Object.assign((id: string) => ROUTES[id], {
  keys: () => Object.keys(ROUTES),
  resolve: (id: string) => id,
  id: "src/app",
});

const runtime = global as unknown as { __DEV__: boolean };
let open: (event: { url: string }) => void;

beforeEach(() => {
  runtime.__DEV__ = false;
  global.fetch = jest.fn(() => Promise.reject(new TypeError("Network request failed"))) as unknown as typeof fetch;
  jest.spyOn(PlatformLinking, "addEventListener").mockImplementation((_, listener) => {
    open = listener;
    return { remove: () => undefined } as ReturnType<typeof PlatformLinking.addEventListener>;
  });
});

afterEach(() => {
  runtime.__DEV__ = true;
  jest.restoreAllMocks();
});

async function start(url: string | null) {
  jest.spyOn(PlatformLinking, "getInitialURL").mockResolvedValue(url);
  await render(<ExpoRoot context={context as unknown as Parameters<typeof ExpoRoot>[0]["context"]} />);
  expect(await screen.findByText("Indisponible")).toBeOnTheScreen();
}

// First: the router keeps the URL it starts from for the life of the process.
it("starts on the first screen though expo-linking refuses to make a URL without a scheme", async () => {
  await start(null);
  expect(screen.getByRole("heading", { name: "Bienvenue" })).toBeOnTheScreen();
  expect(jest.mocked(Linking.createURL).mock.results).toEqual([
    { type: "throw", value: expect.objectContaining({ message: expect.stringContaining("no custom scheme") }) },
  ]);
});

// expo-dev-client registers exp+<slug> in every build that holds it, and opens the application itself
// with the last one. The router adds /_sitemap unless the config turns it off.
const LINKS = [
  "exp+saas-btp-mobile://nowhere",
  "exp+saas-btp-mobile://_sitemap",
  "exp+saas-btp-mobile:///",
  "exp+saas-btp-mobile://expo-development-client/?url=http%3A%2F%2F127.0.0.1%3A8081",
];

it.each(LINKS)("opens the first screen on %s", async (url) => {
  await start(url);
  expect(screen.getByRole("heading", { name: "Bienvenue" })).toBeOnTheScreen();
  expect(router.canGoBack()).toBe(false);
});

it.each(LINKS)("stays on the one first screen when %s arrives while it is open", async (url) => {
  await start(null);
  await act(async () => open({ url }));
  expect(await screen.findAllByRole("heading", { name: "Bienvenue" })).toHaveLength(1);
  expect(router.canGoBack()).toBe(false);
});
