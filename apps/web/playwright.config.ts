import { createPublicKey, generateKeyPairSync } from "node:crypto";
import { mkdtempSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

import { defineConfig } from "@playwright/test";

// The screens at 390px wide, in light and dark (design/field-interface-rules.md), against the built
// application served by `next start` (run `pnpm build` first) and a stub of the API and the identity
// host (e2e/stub-api.mjs). One worker: the tests set the stub's state in turn.
const WEB_PORT = 3100;
/** The same application without the founding page, as it is served unless a setting opens it (e2e/founding.spec.ts). */
const CLOSED_PORT = 3103;
const STUB_PORT = 4010;
const stub = `http://127.0.0.1:${STUB_PORT}`;
const web = `http://127.0.0.1:${WEB_PORT}`;
// The same stub as the identity host, by another name: `localhost` and `127.0.0.1` are two sites to
// the browser, as the identity host and the web application may be, so the callback is a cross-site
// navigation and the cookies' `SameSite` counts.
const identity = `http://localhost:${STUB_PORT}`;
// The BFF's key pair, made for the run: the private half for the application, the public one for the stub.
// Kept in the environment, which the test workers inherit when they read this file again: a test computes
// from it the same counters as the server (e2e/sign-in-limit.spec.ts).
const privateKey = (process.env.E2E_CLIENT_PRIVATE_KEY ??= generateKeyPairSync("ec", { namedCurve: "P-256" }).privateKey.export({
  type: "pkcs8",
  format: "pem",
}) as string);
const publicKey = createPublicKey(privateKey).export({ type: "spki", format: "pem" }) as string;
// The BFF's session database (ADR-ARCH-064), a fresh file for each run, whose path the test workers
// inherit too: a test makes it unreadable (e2e/company.spec.ts).
const sessions = (process.env.E2E_SESSION_DATABASE_PATH ??= join(mkdtempSync(join(tmpdir(), "saas-btp-web-e2e-")), "sessions.db"));

const server = (port: number, foundingPageOpen: string) => ({
  command: `next start -p ${port} -H 127.0.0.1`,
  url: `http://127.0.0.1:${port}/`,
  env: {
    API_BASE_URL: stub,
    IDENTITY_BASE_URL: identity,
    SESSION_DATABASE_PATH: sessions,
    WEB_BASE_URL: web,
    IDENTITY_CLIENT_PRIVATE_KEY: privateKey,
    // The tests' own connections stand for the reverse proxy's.
    WEB_KNOWN_PROXY: "127.0.0.1",
    FOUNDING_PAGE_OPEN: foundingPageOpen,
  },
  reuseExistingServer: false,
});

export default defineConfig({
  testDir: "e2e",
  outputDir: "test-results",
  fullyParallel: false,
  workers: 1,
  forbidOnly: !!process.env.CI,
  retries: 0,
  reporter: [["list"], ["html", { open: "never", outputFolder: "playwright-report" }]],
  use: {
    baseURL: web,
    browserName: "chromium",
    viewport: { width: 390, height: 844 },
    locale: "fr-FR",
    trace: "retain-on-failure",
  },
  projects: [
    { name: "light", use: { colorScheme: "light" } },
    { name: "dark", use: { colorScheme: "dark" } },
  ],
  webServer: [
    {
      command: "node e2e/stub-api.mjs",
      url: `${stub}/__stub/health`,
      env: {
        STUB_PORT: String(STUB_PORT),
        IDENTITY_ORIGIN: identity,
        WEB_CLIENT_PUBLIC_KEY: publicKey,
        WEB_CLIENT_REDIRECT_URI: `${web}/bff/sign-in/callback`,
      },
      reuseExistingServer: false,
    },
    server(WEB_PORT, "true"),
    // Empty, and not absent: a developer's own .env.local could otherwise open it.
    server(CLOSED_PORT, ""),
  ],
});
