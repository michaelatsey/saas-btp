import { relative } from "node:path";
import { fileURLToPath } from "node:url";

import { ESLint, type Linter } from "eslint";
import { describe, expect, it } from "vitest";

import { importBoundaries } from "../../import-boundaries.mjs";

// The import boundaries of ADR-ARCH-070, as the application's own ESLint configuration applies them.
// Each case is source text placed at a path that need not exist; its target does exist:
// `import/no-unresolved`, added here only, reports one that does not, since the boundary rule says
// nothing of an import it cannot resolve.
const WEB = fileURLToPath(new URL("../..", import.meta.url));
const PATHS = "import/no-restricted-paths";
const CLIENTS = "no-restricted-imports";
const SYNTAX = "no-restricted-syntax";
const resolved: Linter.Config = { files: ["**/*.{ts,tsx}"], rules: { "import/no-unresolved": "error" } };

const eslint = new ESLint({ cwd: WEB, overrideConfig: [resolved] });

async function violations(file: string, code: string, linter = eslint): Promise<(string | null)[]> {
  const [result] = await linter.lintText(`${code}\n`, { filePath: file });
  return result.messages.filter((m) => m.severity === 2).map((m) => m.ruleId);
}

const importing = (specifier: string) => `import "${specifier}";`;

const CARD = "@/features/service-status/service-status";

describe("an import that crosses a boundary is refused", () => {
  it.each([
    ["src/app/page.tsx", "@/server/clients"],
    ["src/app/page.tsx", "@/server/session"],
    ["src/app/page.tsx", "@/server/bff/csrf"],
    ["src/app/(group)/[id]/layout.tsx", "@/server/config"],
    ["src/app/x/route.ts", CARD],
    ["src/app/x/route.ts", "@/components/ui/button"],
    ["src/app/x/route.ts", "@/app/layout"],
    ["src/features/service-status/x.tsx", "@/server/clients"],
    ["src/features/service-status/x.tsx", "@/server/session/store"],
    ["src/features/service-status/x.tsx", "@/app/sign-in/page"],
    ["src/components/x.tsx", CARD],
    ["src/components/x.tsx", "@/server/data/service-status"],
    ["src/components/ui/x.tsx", "@/app/layout"],
    ["src/lib/x.ts", "@/components/ui/button"],
    ["src/lib/x.ts", CARD],
    ["src/lib/x.ts", "@/server/data/service-status"],
    ["src/lib/x.ts", "@/app/layout"],
    ["src/server/x.ts", "@/components/ui/button"],
    ["src/server/data/x.ts", CARD],
    ["src/server/bff/x.ts", "@/app/layout"],
    ["src/proxy.ts", CARD],
    ["src/instrumentation.ts", "@/components/ui/button"],
    ["src/app/page.tsx", "@/app/bff/[target]/[...path]/route"],
    ["src/app/page.tsx", "./health/ready/route"],
    // No source file imports a test, a screen test's helper or the tooling.
    ["src/lib/x.ts", "../../tests/support/theme"],
    ["src/features/service-status/x.tsx", "../../../e2e/rules"],
    ["src/server/x.ts", "../../next.config"],
    // Nor another workspace package by its path, the generated clients among them.
    ["src/components/x.tsx", "../../../../packages/api-client/src/index"],
  ])("%s importing %s", async (file, specifier) => {
    expect(await violations(file, importing(specifier))).toEqual([PATHS]);
  });

  it("one feature importing another", async () => {
    // The same function as eslint.config.mjs, given a second feature.
    const two = new ESLint({ cwd: WEB, overrideConfig: [resolved, ...importBoundaries(["service-status", "other"])] });
    expect(await violations("src/features/other/x.tsx", importing(CARD), two)).toEqual([PATHS]);
    expect(await violations("src/features/other/x.tsx", importing("../service-status/service-status"), two)).toEqual([PATHS]);
    expect(await violations("src/features/service-status/x.tsx", importing("./service-status"), two)).toEqual([]);
  });

  it.each([
    ["a relative path", 'import "../server/config";'],
    ["a re-export", 'export { readServerConfig } from "@/server/config";'],
    ["a type import", 'import type { ServerConfig } from "@/server/config";\nexport type A = ServerConfig;'],
    ["a dynamic import", 'export const load = () => import("@/server/config");'],
  ])("written as %s", async (_form, code) => {
    expect(await violations("src/components/x.ts", code)).toEqual([PATHS]);
  });
});

describe("a module specifier the boundaries cannot follow is refused", () => {
  it.each([
    ["a template literal", "export const load = () => import(`@/server/config`);"],
    ["a variable", 'const path = "@/server/config";\nexport const load = () => import(path);'],
    ["require", 'export const config = require("@/server/config");'],
    ["import = require", 'import config = require("@/server/config");\nexport { config };'],
    ["a type's import()", 'export type A = import("@/server/config").ServerConfig;'],
  ])("%s", async (_form, code) => {
    expect(await violations("src/components/x.ts", code)).toContain(SYNTAX);
    expect(await violations("src/server/x.ts", code)).toContain(SYNTAX);
    expect(await violations("tests/server/x.test.ts", code)).toContain(SYNTAX);
  });
});

describe("the generated clients are the server's only", () => {
  const clients = ["@saas-btp/api-client", "@saas-btp/api-client/client", "@saas-btp/identity-client", "@saas-btp/identity-client/client"];
  const outside = [
    "src/app/page.tsx",
    "src/app/x/route.ts",
    "src/features/service-status/x.tsx",
    "src/components/x.tsx",
    "src/lib/x.ts",
    "src/proxy.ts",
    "tests/server/x.test.ts",
    "e2e/x.spec.ts",
    "next.config.ts",
  ];
  // The same packages, by the path of their files.
  const byPath = ["packages/api-client/src/index", "packages/api-client/src/client/index", "packages/identity-client/src/index", "packages/identity-client/src/client/index"];

  it.each(outside.flatMap((file) => clients.map((client) => [file, client])))("%s importing %s", async (file, client) => {
    expect(await violations(file, importing(client))).toContain(CLIENTS);
    // `no-restricted-imports` sees neither `import()` nor a path: the boundary sees both.
    expect(await violations(file, `export const load = () => import("${client}");`)).toEqual([PATHS]);
  });

  it.each(outside.flatMap((file) => byPath.map((path) => [file, path])))("%s importing the files of %s", async (file, path) => {
    const specifier = `${"../".repeat(file.split("/").length + 1)}${path}`;
    expect(await violations(file, importing(specifier))).toEqual([PATHS]);
    expect(await violations(file, `export const load = () => import("${specifier}");`)).toEqual([PATHS]);
  });

  it.each(clients)("src/server importing %s is accepted", async (client) => {
    expect(await violations("src/server/x.ts", importing(client))).toEqual([]);
    expect(await violations("src/server/data/x.ts", `export const load = () => import("${client}");`)).toEqual([]);
  });
});

describe("an import within the boundaries is accepted", () => {
  it.each([
    ["src/app/page.tsx", CARD],
    ["src/app/page.tsx", "@/components/ui/button"],
    ["src/app/page.tsx", "@/lib/product"],
    ["src/app/page.tsx", "@/server/data/service-status"],
    ["src/app/layout.tsx", "./globals.css"],
    ["src/app/x/route.ts", "@/server/session"],
    ["src/app/x/route.ts", "@/lib/product"],
    ["src/features/service-status/x.tsx", "./api-status"],
    ["src/features/service-status/x.tsx", "@/components/ui/button"],
    ["src/features/service-status/x.tsx", "@/lib/product"],
    ["src/features/service-status/x.tsx", "@/server/data/service-status"],
    ["src/components/x.tsx", "./ui/button"],
    ["src/components/x.tsx", "@/lib/utils"],
    ["src/lib/x.ts", "./product"],
    ["src/server/data/x.ts", "../clients"],
    ["src/server/x.ts", "@/lib/product"],
    ["src/proxy.ts", "@/server/bff/csrf"],
    ["src/instrumentation.ts", "@/server/config"],
    // The tests and the tooling import what they check.
    ["tests/server/service-status.test.ts", "../../src/server/data/service-status"],
    ["tests/x.test.ts", "../src/app/sign-in/page"],
    ["e2e/x.spec.ts", "./rules"],
    ["tests/server/x.test.ts", "../../src/app/health/ready/route"],
    // A package is no file of the application.
    ["src/lib/x.ts", "cn"],
  ])("%s importing %s", async (file, specifier) => {
    expect(await violations(file, importing(specifier))).toEqual([]);
  });
});

describe("an inline comment silences no boundary", () => {
  const CLIENT = "../../../../packages/api-client/src/index";
  it.each([
    ["eslint-disable-next-line", `// eslint-disable-next-line import/no-restricted-paths\nimport "${CLIENT}";`],
    ["eslint-disable-line", `import "${CLIENT}"; // eslint-disable-line`],
    ["eslint-disable", `/* eslint-disable */\nimport "${CLIENT}";`],
    ["a rule turned off", `/* eslint import/no-restricted-paths: "off" */\nimport "${CLIENT}";`],
  ])("%s", async (_comment, code) => {
    expect(await violations("tests/server/x.test.ts", code)).toEqual([PATHS]);
    expect(await violations("src/components/x.tsx", code)).toEqual([PATHS]);
    expect(await violations("e2e/x.spec.ts", code.replace(CLIENT, "../../../packages/api-client/src/index"))).toEqual([PATHS]);
    expect(await violations("next.config.ts", code.replace(CLIENT, "../../packages/api-client/src/index"))).toEqual([PATHS]);
  });
});

describe("a CommonJS file has the same boundaries", () => {
  // eslint-config-next registers the import plugin for every extension but this one.
  const load = (specifier: string) => `module.exports = () => import("${specifier}");`;
  it.each([
    ["postcss.config.cjs", "../../packages/api-client/src/index"],
    ["tests/support/x.cjs", "@saas-btp/identity-client"],
    ["src/lib/x.cjs", "@/server/config"],
  ])("%s loading %s is refused", async (file, specifier) => {
    expect(await violations(file, load(specifier))).toEqual([PATHS]);
  });

  it("one that crosses none is linted and accepted", async () => {
    expect(await violations("postcss.config.cjs", "module.exports = {};")).toEqual([]);
    expect(await violations("src/lib/x.cjs", load("@/lib/product"))).toEqual([]);
  });
});

it("no file the lint covers crosses a boundary, the tests and the tooling included", { timeout: 60_000 }, async () => {
  const results = await new ESLint({ cwd: WEB, allowInlineConfig: false }).lintFiles(["."]);
  const linted = results.map((r) => relative(WEB, r.filePath));
  expect(linted).toEqual(expect.arrayContaining(["src/app/(product)/page.tsx", "tests/server/service-status.test.ts", "e2e/rules.ts", "next.config.ts", "eslint.config.mjs"]));
  const crossed = results.flatMap((r) =>
    r.messages.filter((m) => [PATHS, CLIENTS, SYNTAX].includes(m.ruleId ?? "")).map((m) => `${relative(WEB, r.filePath)}:${m.line} ${m.message}`),
  );
  expect(crossed).toEqual([]);
});
