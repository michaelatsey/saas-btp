import { render, screen } from "@testing-library/react-native";

import { resolveAppConfig } from "../config/resolve";
import { Root } from "../src/App";

// The development variant starts on its first screen with no variable set: the empty environment of a
// production-mode command (expo export, an EAS build of the development profile), through the same
// resolution app.config.ts uses, then the application's own reader of `extra`.
function extraOf(env: Record<string, string | undefined>) {
  const resolved = resolveAppConfig(env);
  return { variant: resolved.variant, apiBaseUrl: resolved.apiBaseUrl, identityBaseUrl: resolved.identityBaseUrl };
}

beforeEach(() => {
  // No network in the tests: the service reads as unavailable.
  global.fetch = jest.fn(() => Promise.reject(new TypeError("Network request failed"))) as unknown as typeof fetch;
  jest.spyOn(console, "error").mockImplementation(() => undefined);
});

afterEach(() => jest.restoreAllMocks());

it("starts the development variant on its first screen with no variable set", async () => {
  await render(<Root extra={extraOf({})} />);
  expect(screen.getByRole("heading", { name: "Bienvenue" })).toBeOnTheScreen();
  expect(screen.queryByTestId("config-error")).not.toBeOnTheScreen();
  expect(await screen.findByText("Indisponible")).toBeOnTheScreen();
  expect(console.error).not.toHaveBeenCalled();
});

it("shows the configuration error in French when the build carries no address", async () => {
  const { identityBaseUrl } = extraOf({});
  await render(<Root extra={{ identityBaseUrl }} />);
  expect(screen.getByTestId("config-error")).toBeOnTheScreen();
  expect(screen.getByRole("heading", { name: "L’application est mal configurée" })).toBeOnTheScreen();
  expect(screen.queryByText("Bienvenue")).not.toBeOnTheScreen();
  // The connection and synchronisation state stays visible on this screen too.
  expect(screen.getByTestId("status-connection")).toBeOnTheScreen();
  expect(screen.getByTestId("status-sync")).toBeOnTheScreen();
  expect(console.error).toHaveBeenCalledWith(expect.stringContaining("API_BASE_URL"));
});
