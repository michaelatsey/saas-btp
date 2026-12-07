import { mkdtempSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

import { defineConfig } from "@playwright/test";

// The screens at 390px wide, in light and dark (design/field-interface-rules.md), against the built
// application served by `next start` (run `pnpm build` first) and a stub of the API and the identity
// host (e2e/stub-api.mjs). One worker: the tests set the stub's state in turn.
const WEB_PORT = 3100;
const STUB_PORT = 4010;
const stub = `http://127.0.0.1:${STUB_PORT}`;
// The BFF's session database (ADR-ARCH-064), a fresh file for each run.
const sessions = join(mkdtempSync(join(tmpdir(), "saas-btp-web-e2e-")), "sessions.db");

export default defineConfig({
  testDir: "e2e",
  outputDir: "test-results",
  fullyParallel: false,
  workers: 1,
  forbidOnly: !!process.env.CI,
  retries: 0,
  reporter: [["list"], ["html", { open: "never", outputFolder: "playwright-report" }]],
  use: {
    baseURL: `http://127.0.0.1:${WEB_PORT}`,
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
      env: { STUB_PORT: String(STUB_PORT) },
      reuseExistingServer: false,
    },
    {
      command: `next start -p ${WEB_PORT} -H 127.0.0.1`,
      url: `http://127.0.0.1:${WEB_PORT}/`,
      env: { API_BASE_URL: stub, IDENTITY_BASE_URL: stub, SESSION_DATABASE_PATH: sessions },
      reuseExistingServer: false,
    },
  ],
});
