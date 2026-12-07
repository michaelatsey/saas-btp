import { defineConfig } from "@playwright/test";

// The first screen at 390px wide, in light and dark (design/field-interface-rules.md), rendered by
// react-native-web from the web export (`export:web` first, built with SCREEN_CHECK=1 and the test
// addresses below) and served by `expo serve`. The API is answered by page.route (e2e/). It proves the
// theme's values, the layout and the labels as the web renderer exposes them, not Android's drawing
// or accessibility tree (#313).
const PORT = 3200;

export default defineConfig({
  testDir: "e2e",
  outputDir: "test-results",
  fullyParallel: false,
  workers: 1,
  forbidOnly: !!process.env.CI,
  retries: 0,
  reporter: [["list"], ["html", { open: "never", outputFolder: "playwright-report" }]],
  use: {
    baseURL: `http://127.0.0.1:${PORT}`,
    browserName: "chromium",
    viewport: { width: 390, height: 844 },
    locale: "fr-FR",
    trace: "retain-on-failure",
  },
  projects: [
    { name: "light", use: { colorScheme: "light" } },
    { name: "dark", use: { colorScheme: "dark" } },
  ],
  webServer: {
    command: `expo serve dist/web --port ${PORT}`,
    url: `http://127.0.0.1:${PORT}/`,
    reuseExistingServer: false,
  },
});
