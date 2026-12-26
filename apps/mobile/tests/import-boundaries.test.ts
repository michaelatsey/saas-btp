/** @jest-environment node */
import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";

import { ESLint } from "eslint";

// The application's own ESLint config, the one `lint` runs in CI, on files that break the import
// boundaries of ADR-ARCH-069 decision 4 and on files that respect them. ESLint loads its config with
// a dynamic import, which Jest does not run: the config is given to it as an object.
const ROOT = join(__dirname, "..");
const options = { cwd: ROOT, overrideConfigFile: true, overrideConfig: jest.requireActual("../eslint.config.js") } as const;
const eslint = new ESLint(options);

const PATH = "import/no-restricted-paths";
const UNRESOLVED = "import/no-unresolved";
const UNRESOLVED_TYPE = "boundaries/types-resolve";
const SYNTAX = "no-restricted-syntax";
const NAMED = "no-restricted-imports";

async function errors(file: string, code: string) {
  const [result] = await eslint.lintText(code, { filePath: join(ROOT, file) });
  return result.messages.filter(({ severity }) => severity === 2).map(({ ruleId, message }) => ({ ruleId, message }));
}

const HOME = "src/features/home/new.tsx";
const OTHER = "@/features/configuration/ConfigErrorScreen";

describe("refuses", () => {
  // The file, what it holds, the rule that refuses it.
  it.each([
    // A route
    ["src/app/new.tsx", 'import { StatusBadge } from "@/ui/StatusBadge"; export default StatusBadge;', PATH],
    ["src/app/new.tsx", 'import { ping } from "@saas-btp/api-client"; export default ping;', PATH],
    ["src/app/new.tsx", 'import { resolveAppConfig } from "../../config/resolve"; export default resolveAppConfig;', PATH],
    // A feature
    [HOME, `import { ConfigErrorScreen } from "${OTHER}"; export const x = ConfigErrorScreen;`, PATH],
    [HOME, 'import { ConfigErrorScreen } from "../configuration/ConfigErrorScreen"; export const x = ConfigErrorScreen;', PATH],
    [HOME, `import "${OTHER}";`, PATH],
    [HOME, `import type { X } from "${OTHER}"; export type Y = X;`, PATH],
    [HOME, `export { ConfigErrorScreen } from "${OTHER}";`, PATH],
    [HOME, `export type { X } from "${OTHER}";`, PATH],
    [HOME, `export * from "${OTHER}";`, PATH],
    [HOME, `export const x = () => import("${OTHER}");`, PATH],
    [HOME, 'import Index from "@/app/index"; export const x = Index;', PATH],
    [HOME, 'import { resolveAppConfig } from "../../../config/resolve"; export const x = resolveAppConfig;', PATH],
    [HOME, 'import registry from "../../../../../design/registry.json"; export const x = registry;', PATH],
    [HOME, 'import { x } from "../../../../web/e2e/rules"; export const y = x;', PATH],
    [HOME, 'import x from "../../../tests/theme.test"; export const y = x;', PATH],
    // src/ui
    ["src/ui/new.tsx", 'import { HomeScreen } from "@/features/home/HomeScreen"; export const x = HomeScreen;', PATH],
    ["src/ui/new.tsx", 'import { PRODUCT_NAME } from "@/config/product"; export const x = PRODUCT_NAME;', PATH],
    ["src/ui/new.tsx", 'import type { Client } from "@saas-btp/api-client/client"; export type X = Client;', PATH],
    // src/theme
    ["src/theme/new.ts", 'import { BODY_TEXT } from "@/ui/field"; export const x = BODY_TEXT;', PATH],
    ["src/theme/new.ts", 'import { createClient } from "@saas-btp/identity-client/client"; export const x = createClient;', PATH],
    // src/config
    ["src/config/new.ts", 'import { themes } from "@/theme/theme"; export const x = themes;', PATH],
    ["src/config/new.ts", 'import { ping } from "@saas-btp/api-client"; export const x = ping;', PATH],
    // src/clients.ts
    ["src/clients.ts", 'import { themes } from "@/theme/theme"; export const x = themes;', PATH],
    // src/session
    ["src/session/new.ts", 'import { HomeScreen } from "@/features/home/HomeScreen"; export const x = HomeScreen;', PATH],
    ["src/session/new.ts", 'import { BODY_TEXT } from "@/ui/field"; export const x = BODY_TEXT;', PATH],
    ["src/session/new.ts", 'import { themes } from "@/theme/theme"; export const x = themes;', PATH],
    ["src/session/new.ts", 'import { useRouter } from "expo-router"; export const x = useRouter;', NAMED],
    ["src/clients.ts", 'import { createSession } from "@/session/session"; export const x = createSession;', PATH],
    ["src/ui/new.tsx", 'import { createSession } from "@/session/session"; export const x = createSession;', PATH],
    // The build configuration
    ["config/new.ts", 'import { createClients } from "../src/clients"; export const x = createClients;', PATH],
    ["app.config.ts", 'import { readRuntimeConfig } from "./src/config/runtime-config"; export default readRuntimeConfig;', PATH],
    // The router outside the routes
    [HOME, 'import { useRouter } from "expo-router"; export const x = useRouter;', NAMED],
    [HOME, 'import type { Href } from "expo-router"; export type X = Href;', NAMED],
    ["src/ui/new.tsx", 'import Head from "expo-router/head"; export const x = Head;', NAMED],
    [HOME, 'export const x = () => import("expo-router");', SYNTAX],
    // The import forms the boundary rule cannot read
    [HOME, `export const x = () => import(\`${OTHER}\`);`, SYNTAX],
    [HOME, "export const x = (name: string) => import(name);", SYNTAX],
    [HOME, `export const x = require("${OTHER}");`, SYNTAX],
    [HOME, `export const x = require(\`${OTHER}\`);`, SYNTAX],
    [HOME, 'export const x = require.context("../configuration");', SYNTAX],
    [HOME, `const load = require; export const x = load("${OTHER}");`, SYNTAX],
    [HOME, `import x = require("${OTHER}"); export { x };`, SYNTAX],
    [HOME, `export type X = import("${OTHER}").X;`, SYNTAX],
    ["src/app/new.tsx", "export const x = () => import(`@/ui/field`);", SYNTAX],
    ["app.config.ts", 'export default require("./src/clients");', SYNTAX],
    // A path that does not resolve
    [HOME, 'import { x } from "@/features/configuration/nowhere"; export const y = x;', UNRESOLVED],
    [HOME, 'import { type X } from "@/features/configuration/nowhere"; export type Y = X;', UNRESOLVED],
    [HOME, 'import type { X } from "@/features/configuration/nowhere"; export type Y = X;', UNRESOLVED_TYPE],
    [HOME, 'export type { X } from "@/features/configuration/nowhere";', UNRESOLVED_TYPE],
    [HOME, 'export type * from "@/features/configuration/nowhere";', UNRESOLVED_TYPE],
    // A file without a place
    ["src/new.ts", "export const x = 1;", SYNTAX],
    ["src/utils/new.ts", "export const x = 1;", SYNTAX],
    ["src/features/new.ts", "export const x = 1;", SYNTAX],
    ["src/features/home/new.test.ts", "export const x = 1;", SYNTAX],
    ["src/app/new.test.tsx", "export const x = 1;", SYNTAX],
  ])("%s: %s", async (file, code, rule) => {
    const found = await errors(file, code);
    expect(found).toContainEqual({ ruleId: rule, message: expect.any(String) });
    // The message leads to the decision, except the ones of eslint-plugin-import on a missing file.
    if (rule !== UNRESOLVED && rule !== UNRESOLVED_TYPE) expect(found.map(({ message }) => message).join()).toContain("ADR-ARCH-069");
  });
});

describe("accepts", () => {
  it.each([
    [
      "src/app/new.tsx",
      `import { useRouter } from "expo-router"; import { useClients } from "@/clients"; import { PRODUCT_NAME } from "@/config/product";
       import { HomeScreen } from "@/features/home/HomeScreen"; import { themes } from "@/theme/theme";
       export default [useRouter, useClients, PRODUCT_NAME, HomeScreen, themes];`,
    ],
    [
      HOME,
      `import { ping } from "@saas-btp/api-client"; import type { Client } from "@saas-btp/identity-client/client"; import { Text } from "react-native";
       import { useClients } from "@/clients"; import { PRODUCT_NAME } from "@/config/product"; import { useTheme } from "@/theme/theme";
       import { BODY_TEXT } from "@/ui/field"; import type { ServiceState } from "./service-status";
       export type { ReadStatus } from "@/features/home/use-service-status"; export type X = [Client, ServiceState];
       export const x = [ping, Text, useClients, PRODUCT_NAME, useTheme, BODY_TEXT, () => import("./api-status")];`,
    ],
    ["src/ui/new.tsx", 'import { useTheme } from "@/theme/theme"; import { ICON } from "./field"; export const x = [useTheme, ICON];'],
    ["src/theme/new.ts", 'import registry from "../../../../design/registry.json"; export const x = registry;'],
    ["src/config/new.ts", 'import Constants from "expo-constants"; import { PRODUCT_NAME } from "./product"; export const x = [Constants, PRODUCT_NAME];'],
    [
      "src/clients.ts",
      `import { createClient } from "@saas-btp/api-client/client"; import { createConfig } from "@saas-btp/identity-client/client";
       import type { RuntimeConfig } from "@/config/runtime-config"; export type X = RuntimeConfig; export const x = [createClient, createConfig];`,
    ],
    [
      "src/session/new.ts",
      `import { readMeans } from "@saas-btp/identity-client"; import { useClients } from "@/clients"; import type { RuntimeConfig } from "@/config/runtime-config";
       import { createSession } from "./session"; export type X = RuntimeConfig; export const x = [readMeans, useClients, createSession];`,
    ],
    ["src/app/new.tsx", 'import { useSession } from "@/session/session-context"; export default useSession;'],
    [HOME, 'import { useSession } from "@/session/session-context"; export const x = useSession;'],
    [
      "app.config.ts",
      'import { resolveAppConfig } from "./config/resolve"; import { PRODUCT_NAME } from "./src/config/product"; export default [resolveAppConfig, PRODUCT_NAME];',
    ],
    ["config/new.ts", 'import { PRODUCT_NAME } from "../src/config/product"; export const x = PRODUCT_NAME;'],
    [
      "tests/app/new.test.tsx",
      'import { renderRouter } from "expo-router/testing-library"; import { resolveAppConfig } from "../../config/resolve"; export const x = [renderRouter, resolveAppConfig];',
    ],
    ["e2e/new.spec.ts", 'import * as rules from "../../web/e2e/rules"; export const x = rules;'],
  ])("%s: %s", async (file, code) => {
    expect(await errors(file, code)).toEqual([]);
  });
});

it("finds nothing in the shipped code, comments that disable a rule ignored", async () => {
  // import/namespace is no boundary rule, and `lint` runs it: it parses each npm package a file imports
  // (lucide-react-native, culori), which took most of this test's time.
  const strict = new ESLint({ ...options, allowInlineConfig: false, ruleFilter: ({ ruleId }) => ruleId !== "import/namespace" });
  const files = ["app.config.ts", ...["src", "config"].flatMap((folder) => readdirSync(join(ROOT, folder), { recursive: true }).map((name) => join(folder, String(name))))].filter(
    (name) => /\.[cm]?[jt]sx?$/.test(name),
  );
  expect(files).toEqual(expect.arrayContaining(["app.config.ts", "config/resolve.ts", "src/app/_layout.tsx", "src/clients.ts"]));
  for (const file of files) {
    const [{ messages }] = await strict.lintText(readFileSync(join(ROOT, file), "utf8"), { filePath: join(ROOT, file) });
    expect({ file, errors: messages.filter(({ severity }) => severity === 2) }).toEqual({ file, errors: [] });
  }
});
