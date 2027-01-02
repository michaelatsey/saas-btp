import { defineConfig, globalIgnores } from "eslint/config";
import nextVitals from "eslint-config-next/core-web-vitals";
import nextTs from "eslint-config-next/typescript";

import { importBoundaries } from "./import-boundaries.mjs";

// The generated clients are the server's only (ADR-ARCH-059 decisions 3 and 11): no page or
// script of the browser imports them. `server-only` in src/server/ fails the build as well.
const clientPackages = {
  patterns: [
    {
      group: ["@saas-btp/api-client", "@saas-btp/api-client/*", "@saas-btp/identity-client", "@saas-btp/identity-client/*"],
      message: "The generated clients are imported from src/server/ only (ADR-ARCH-059 decision 11).",
    },
  ],
};

const eslintConfig = defineConfig([
  ...nextVitals,
  ...nextTs,
  {
    files: ["**/*.{ts,tsx,mts,js,mjs}"],
    ignores: ["src/server/**"],
    rules: { "no-restricted-imports": ["error", clientPackages] },
  },
  ...importBoundaries(),
  // The link of this file goes to a Route Handler that serves once, not to a page: next/link could ask
  // for it ahead of the person, or fetch it instead of navigating (ADR-ARCH-059 decision 6).
  { files: ["src/features/access-platform/sign-in-completion.tsx"], rules: { "@next/next/no-html-link-for-pages": "off" } },
  // As shadcn/ui ships it (ADR-ARCH-093).
  { files: ["src/components/hooks/use-mobile.ts"], rules: { "react-hooks/set-state-in-effect": "off" } },
  // No comment in a file turns a rule off, or it would silence an import boundary (ADR-ARCH-070): an
  // exception is written here, for the files it names.
  { linterOptions: { noInlineConfig: true } },
  // Override default ignores of eslint-config-next.
  globalIgnores([
    // Default ignores of eslint-config-next:
    ".next/**",
    "out/**",
    "build/**",
    "next-env.d.ts",
    // Generated or downloaded output.
    ".next-preview/**",
    ".registry/**",
    "playwright-report/**",
    "test-results/**",
  ]),
]);

export default eslintConfig;
