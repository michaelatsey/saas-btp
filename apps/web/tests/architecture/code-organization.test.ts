import { readdirSync, readFileSync } from "node:fs";
import { join, relative } from "node:path";
import { fileURLToPath } from "node:url";

import { ESLint } from "eslint";
import { describe, expect, it } from "vitest";

// Where each file goes (ADR-ARCH-070). A file outside the folders below would have no import
// boundary: adding a folder is a change to that decision, not to this list alone.
const WEB = fileURLToPath(new URL("../..", import.meta.url));
const AREAS = ["app", "components", "features", "lib", "server"];
const ROOT_FILES = ["instrumentation.ts", "proxy.ts"];
const TEST_FOLDERS = [...AREAS, "architecture", "container", "support", "theme"];

// The routing and metadata files of Next.js's project structure guide, and the web app manifest's.
const ROUTING_FILE = /^(page|layout|template|loading|error|global-error|not-found|default)\.tsx$|^route\.ts$/;
const METADATA_FILE =
  /^favicon\.ico$|^(icon|apple-icon|opengraph-image|twitter-image)\d*(\.alt\.txt|\.(ico|jpe?g|png|gif|svg|tsx?))$|^(sitemap\.(xml|ts)|robots\.(txt|ts)|manifest\.(json|webmanifest|ts))$/;

function files(directory: string): string[] {
  return readdirSync(join(WEB, directory), { recursive: true, withFileTypes: true })
    .filter((entry) => entry.isFile())
    .map((entry) => relative(WEB, join(entry.parentPath, entry.name)));
}

describe("every file has its place", () => {
  it("src/ holds the five areas and Next.js's root files only", () => {
    const entries = readdirSync(join(WEB, "src"), { withFileTypes: true });
    expect(entries.filter((e) => e.isDirectory() && !AREAS.includes(e.name)).map((e) => e.name)).toEqual([]);
    expect(entries.filter((e) => !e.isDirectory() && !ROOT_FILES.includes(e.name)).map((e) => e.name)).toEqual([]);
  });

  it("src/app/ holds routes only: Next.js's special files and the stylesheet", () => {
    const strays = files("src/app").filter((file) => {
      const name = file.split("/").at(-1) ?? "";
      return !ROUTING_FILE.test(name) && !METADATA_FILE.test(name) && file !== "src/app/globals.css";
    });
    expect(strays).toEqual([]);
  });

  it("src/features/ holds one kebab-case folder per feature", () => {
    const entries = readdirSync(join(WEB, "src/features"), { withFileTypes: true });
    expect(entries.length).toBeGreaterThan(0);
    expect(entries.filter((e) => !e.isDirectory() || !/^[a-z0-9]+(-[a-z0-9]+)*$/.test(e.name)).map((e) => e.name)).toEqual([]);
  });

  it("tests/ holds one folder per area, and those of the checks that belong to none", () => {
    const entries = readdirSync(join(WEB, "tests"), { withFileTypes: true });
    expect(entries.filter((e) => !e.isDirectory() || !TEST_FOLDERS.includes(e.name)).map((e) => e.name)).toEqual([]);
  });
});

it("every module of src/ has an import boundary", async () => {
  const eslint = new ESLint({ cwd: WEB });
  const modules = files("src").filter((file) => !/\.(css|ico|jpe?g|png|gif|svg|xml|txt|json|webmanifest|woff2)$/.test(file));
  const unbound: string[] = [];
  for (const file of modules) {
    const rules = (await eslint.calculateConfigForFile(join(WEB, file)))?.rules ?? {};
    if (rules["import/no-restricted-paths"]?.[0] !== 2 || rules["no-restricted-syntax"]?.[0] !== 2) unbound.push(file);
  }
  expect(modules.length).toBeGreaterThan(0);
  expect(unbound).toEqual([]);
});

it("every module of src/server/ refuses a client import, except the two that cannot", () => {
  // `server-only` fails the build when a Client Component imports the module. The proxy is not bundled
  // under the condition it needs (bff/csrf.ts), and a test runs the store in plain Node.js
  // (session/store.ts). Neither is in src/server/data/, all a screen may import.
  const unmarked = files("src/server").filter((file) => !/^import "server-only";$/m.test(readFileSync(join(WEB, file), "utf8")));
  expect(unmarked.sort()).toEqual(["src/server/bff/csrf.ts", "src/server/session/store.ts"]);
});
