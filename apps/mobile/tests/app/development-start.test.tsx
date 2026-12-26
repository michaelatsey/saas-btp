import { fireEvent, renderRouter, screen } from "expo-router/testing-library";

import { resolveAppConfig } from "../../config/resolve";

// The development variant starts on its first screen with no variable set: the empty environment of a
// production-mode command (expo export, an EAS build of the development profile), through the same
// resolution app.config.ts uses, then the application's own reader of `extra` and the real routes.
let mockExtra: Record<string, unknown>;

jest.mock("@/config/runtime-config", () => {
  const actual = jest.requireActual("@/config/runtime-config");
  return { ...actual, readRuntimeConfig: () => actual.readRuntimeConfig(mockExtra) };
});

function extraOf(env: Record<string, string | undefined>) {
  const resolved = resolveAppConfig(env);
  return { variant: resolved.variant, apiBaseUrl: resolved.apiBaseUrl, identityBaseUrl: resolved.identityBaseUrl, signInReturnUrl: resolved.signInReturnUrl };
}

async function start(extra: Record<string, unknown>, initialUrl = "/") {
  mockExtra = extra;
  await renderRouter("./src/app", { initialUrl });
}

beforeEach(() => {
  // No network in the tests: the service reads as unavailable.
  global.fetch = jest.fn(() => Promise.reject(new TypeError("Network request failed"))) as unknown as typeof fetch;
  jest.spyOn(console, "error").mockImplementation(() => undefined);
});

afterEach(() => jest.restoreAllMocks());

it("starts the development variant on its first screen with no variable set", async () => {
  await start(extraOf({}));
  expect(screen.getByRole("heading", { name: "Bienvenue" })).toBeOnTheScreen();
  expect(screen.queryByTestId("config-error")).not.toBeOnTheScreen();
  expect(await screen.findByText("Indisponible")).toBeOnTheScreen();
  expect(console.error).not.toHaveBeenCalled();
});

it("says that a build without the web application's address cannot sign in, and opens nothing", async () => {
  await start(extraOf({}), "/sign-in");
  await fireEvent.press(await screen.findByRole("button", { name: "Se connecter" }));
  expect(await screen.findByText(/^Cette version de l’application ne permet pas de se connecter\./)).toBeOnTheScreen();
  expect(global.fetch).not.toHaveBeenCalled();
});

it("opens the first screen on a link to no route", async () => {
  await start(extraOf({}), "/nowhere");
  expect(await screen.findByRole("heading", { name: "Bienvenue" })).toBeOnTheScreen();
  expect(screen).toHavePathname("/");
});

it.each(["/", "/nowhere"])("shows the configuration error in French when the build carries no address, opened on %s", async (url) => {
  const { identityBaseUrl } = extraOf({});
  await start({ identityBaseUrl }, url);
  expect(screen.getByTestId("config-error")).toBeOnTheScreen();
  expect(screen.getByRole("heading", { name: "L’application est mal configurée" })).toBeOnTheScreen();
  expect(screen.queryByText("Bienvenue")).not.toBeOnTheScreen();
  // The connection and synchronisation state stays visible on this screen too.
  expect(screen.getByTestId("status-connection")).toBeOnTheScreen();
  expect(screen.getByTestId("status-sync")).toBeOnTheScreen();
  expect(console.error).toHaveBeenCalledWith(expect.stringContaining("API_BASE_URL"));
});
