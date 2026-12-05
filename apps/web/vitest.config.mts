import { fileURLToPath } from "node:url";
import { defineConfig } from "vitest/config";

// Unit tests only: tests/**. The screens are tested by Playwright, from e2e/ (playwright.config.ts).
export default defineConfig({
  resolve: {
    alias: {
      // `server-only` throws unless it is resolved under the `react-server` condition, which only
      // Next.js's server bundles use; under Vitest the modules that import it are plain Node.js.
      "server-only": fileURLToPath(new URL("./tests/support/server-only.ts", import.meta.url)),
    },
  },
  test: {
    include: ["tests/**/*.test.ts"],
    environment: "node",
  },
});
