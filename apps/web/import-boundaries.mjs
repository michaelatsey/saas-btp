import { readdirSync } from "node:fs";
import { fileURLToPath } from "node:url";

import nextVitals from "eslint-config-next/core-web-vitals";

// The import boundaries between the folders of src/ (ADR-ARCH-070), as ESLint blocks. Each area
// states all it may import; any other file of the repository is refused, the tests, the tooling and
// the generated clients (the server's only, ADR-ARCH-059 decision 11) included. Packages installed
// from npm are free.
const REPOSITORY = fileURLToPath(new URL("../..", import.meta.url));
const INSTALLED = ["./node_modules", "./apps/web/node_modules"];
const CLIENTS = ["packages/api-client", "packages/identity-client"];
const MODULES = "*.{js,jsx,mjs,cjs,ts,tsx,mts,cts}";

// `import/no-restricted-paths` follows a specifier written as a plain string, and nothing else.
const UNFOLLOWED = ["ImportExpression[source.type!='Literal']", "CallExpression[callee.name='require']", "TSImportEqualsDeclaration", "TSImportType"].map(
  (selector) => ({ selector, message: "The import boundaries follow a plain string in import, export ... from or import() only (ADR-ARCH-070)." }),
);

const specifiers = { "no-restricted-syntax": ["error", ...UNFOLLOWED] };
const restricted = (zones) => ({ "import/no-restricted-paths": ["error", { basePath: REPOSITORY, zones: zones.map((zone) => ({ target: ".", ...zone })) }] });

/** One area: the files it holds, and the folders they may import, `never` excepted. */
function area(files, may, { ignores = [], never = [] } = {}) {
  const folders = may.map((folder) => (folder.startsWith("packages/") ? `./${folder}` : `./apps/web/src/${folder}`));
  return {
    files,
    ignores,
    rules: {
      ...restricted([{ from: ".", except: [...folders, ...INSTALLED], message: `This file may import ${may.join(", ")} only (ADR-ARCH-070).` }, ...never]),
      ...specifiers,
    },
  };
}

function featuresOnDisk() {
  return readdirSync(new URL("./src/features/", import.meta.url), { withFileTypes: true })
    .filter((entry) => entry.isDirectory())
    .map((entry) => entry.name);
}

// The tests and the tooling import what they check, the generated clients excepted, by whatever path.
// `no-restricted-imports` (eslint.config.mjs) compares names only, and does not see `import()`.
const outside = {
  files: [`**/${MODULES}`],
  ignores: ["src/**"],
  rules: {
    ...restricted([{ from: CLIENTS.map((folder) => `./${folder}`), message: "The generated clients are imported from src/server/ only (ADR-ARCH-059 decision 11)." }]),
    ...specifiers,
  },
};

// A Route Handler is called over HTTP: imported, it would reach the server past the data access layer.
const routeModule = { from: "./apps/web/src/app/**/route.{js,ts}", message: "No file of src/ imports a Route Handler (ADR-ARCH-070)." };

// eslint-config-next registers the import plugin and its resolvers for every extension but .cjs, which
// ESLint lints too: without them, one such file would stop the whole lint.
const next = nextVitals.find((block) => block.plugins?.import);
const commonJs = { files: ["**/*.cjs"], plugins: { import: next.plugins.import }, settings: next.settings };

/**
 * The blocks, one per area and one per feature: no feature imports another.
 * @param {string[]} [features]
 * @returns {import("eslint").Linter.Config[]}
 */
export function importBoundaries(features = featuresOnDisk()) {
  const route = "src/app/**/route.{js,ts}";
  return [
    commonJs,
    area([`src/app/**/${MODULES}`], ["app", "features", "components", "lib", "server/data"], { ignores: [route], never: [routeModule] }),
    area([route], ["server", "lib"]),
    ...features.map((name) => area([`src/features/${name}/**/${MODULES}`], [`features/${name}`, "components", "lib", "server/data"])),
    area([`src/components/**/${MODULES}`], ["components", "lib"]),
    area([`src/lib/**/${MODULES}`], ["lib"]),
    area([`src/server/**/${MODULES}`], ["server", "lib", ...CLIENTS]),
    area(["src/proxy.ts", "src/instrumentation.ts"], ["server", "lib"]),
    outside,
  ];
}
