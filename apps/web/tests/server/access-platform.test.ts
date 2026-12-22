import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

import { afterEach, beforeEach, expect, it, vi } from "vitest";

import { readSignInState } from "../../src/server/data/access-platform";
import { closeSessionStore, sessionStore } from "../../src/server/session";

const cookie = vi.hoisted(() => ({ value: undefined as string | undefined, site: "none" }));
vi.mock("next/headers", () => ({
  cookies: async () => ({ get: (name: string) => (name === "__Host-Http-session" && cookie.value ? { name, value: cookie.value } : undefined) }),
  headers: async () => new Headers({ "sec-fetch-site": cookie.site }),
}));
vi.mock("next/server", () => ({ connection: async () => {} }));

let dir: string;
beforeEach(() => {
  dir = mkdtempSync(join(tmpdir(), "bff-state-"));
  vi.stubEnv("API_BASE_URL", "https://api.example.test");
  vi.stubEnv("IDENTITY_BASE_URL", "https://id.example.test");
  vi.stubEnv("SESSION_DATABASE_PATH", join(dir, "sessions.db"));
});
afterEach(() => {
  closeSessionStore();
  vi.unstubAllEnvs();
  vi.restoreAllMocks();
  rmSync(dir, { recursive: true, force: true });
});

it("tells a screen whether the person is signed in, and nothing of the session", async () => {
  cookie.value = undefined;
  expect(await readSignInState()).toBe("signed-out");
  cookie.value = sessionStore().create({ refreshToken: "r" }).id;
  expect(await readSignInState()).toBe("signed-in");
  sessionStore().delete(cookie.value);
  expect(await readSignInState()).toBe("ended");
});

it("says so when the session store cannot be read, the cause in the log only", async () => {
  const log = vi.spyOn(console, "error").mockImplementation(() => {});
  cookie.value = "A".repeat(43);
  vi.stubEnv("SESSION_DATABASE_PATH", dir);
  expect(await readSignInState()).toBe("unavailable");
  expect(log).toHaveBeenCalledOnce();
});

// The session cookie is `SameSite=Strict`: a browser that follows a link from another site leaves it out.
it("does not take a person coming from another site for signed out", async () => {
  cookie.value = undefined;
  cookie.site = "cross-site";
  expect(await readSignInState()).toBe("unknown");
  cookie.site = "same-origin";
  expect(await readSignInState()).toBe("signed-out");
});
