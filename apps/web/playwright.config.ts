import { defineConfig } from "@playwright/test";

import { localHosts, newClientKey, newSessionsPath, SCREEN_TEST_PORTS } from "./scripts/local-hosts.mjs";

// The screens at 390px wide (design/field-interface-rules.md), every test in light, and in dark those tagged `@dark`:
// what the theme changes, and a few journeys from end to end. Against the built
// application served by `next start` (run `pnpm build` first) and a stub of the API and the identity
// host (e2e/stub-api.mjs). One worker: the tests set the stub's state in turn.
// The BFF's key pair, made for the run: the private half for the application, the public one for the stub.
// Kept in the environment, which the test workers inherit when they read this file again: a test computes
// from it the same counters as the server (e2e/sign-in-limit.spec.ts).
const privateKey = (process.env.E2E_CLIENT_PRIVATE_KEY ??= newClientKey());
// The BFF's session database (ADR-ARCH-064), a fresh file for each run, whose path the test workers
// inherit too: a test makes it unreadable (e2e/company.spec.ts).
const sessions = (process.env.E2E_SESSION_DATABASE_PATH ??= newSessionsPath("saas-btp-web-e2e"));
const { stub, web, stubEnv, webEnv } = localHosts({ ports: SCREEN_TEST_PORTS, privateKey, sessions });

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
    { name: "dark", grep: /@dark/, use: { colorScheme: "dark" } },
  ],
  webServer: [
    {
      command: "node e2e/stub-api.mjs",
      url: `${stub}/__stub/health`,
      env: stubEnv,
      reuseExistingServer: false,
    },
    {
      command: `next start -p ${SCREEN_TEST_PORTS.web} -H 127.0.0.1`,
      url: `${web}/`,
      env: webEnv,
      reuseExistingServer: false,
    },
  ],
});
