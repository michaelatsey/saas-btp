/* global __dirname */
// The places and the import boundaries of the field application (ADR-ARCH-069 decisions 2 and 4), as
// ESLint rules: `lint` fails on a break, in CI as on a machine. tests/import-boundaries.test.ts breaks
// each of them. A new folder of src/ is added here, with its cases there, by the issue that needs it.
const { readdirSync } = require("node:fs");
const { join } = require("node:path");

const expoConfig = require("eslint-config-expo/flat");

const ROOT = join(__dirname, "..");
const PLACES_RULE = "(ADR-ARCH-069 decision 2)";
const IMPORTS_RULE = "(ADR-ARCH-069 decision 4)";

// Paths from the repository's root, which holds the generated packages and the theme's source.
const src = (...paths) => paths.map((path) => `apps/mobile/src/${path}`);
const NPM_PACKAGES = ["node_modules", "apps/mobile/node_modules"];
const GENERATED_PACKAGES = ["packages/api-client", "packages/identity-client"];

const features = readdirSync(join(ROOT, "src/features"), { withFileTypes: true })
  .filter((entry) => entry.isDirectory())
  .map((entry) => entry.name);

// All a place may import besides npm packages, itself included. Anything else is refused.
const BOUNDARIES = [
  { place: ["src/app"], may: src("app", "features", "session", "theme", "config", "clients.ts") },
  ...features.map((name) => ({
    place: [`src/features/${name}`],
    may: [...src(`features/${name}`, "session", "ui", "theme", "config", "clients.ts"), ...GENERATED_PACKAGES],
  })),
  { place: ["src/session"], may: [...src("session", "config", "clients.ts"), ...GENERATED_PACKAGES] },
  { place: ["src/ui"], may: src("ui", "theme") },
  { place: ["src/theme"], may: [...src("theme"), "design/registry.json"] },
  { place: ["src/config"], may: src("config") },
  { place: ["src/clients.ts"], may: [...src("config"), ...GENERATED_PACKAGES] },
  { place: ["app.config.ts", "config"], may: ["apps/mobile/config", ...src("config/product.ts")] },
];

// import/no-restricted-paths passes over what it cannot read: an import whose path is not a plain
// string, refused here whatever it loads, and a path that does not resolve, refused below.
const unreadable = (selector) => ({
  selector,
  message: `Import with import, export from or import("a plain string"): the boundary check cannot read this form ${IMPORTS_RULE}.`,
});
const UNREADABLE_IMPORTS = [
  unreadable("ImportExpression:not([source.type='Literal'])"),
  unreadable("Identifier[name='require']"),
  unreadable("TSImportEqualsDeclaration"),
  unreadable("TSImportType"),
];

// import/no-unresolved passes over `import type` and `export type`: this rule gives it those, and
// those only, as if they were values.
const noUnresolved = expoConfig.find(({ plugins }) => plugins?.import).plugins.import.rules["no-unresolved"];
const AS_VALUE = { importKind: { value: "value" }, exportKind: { value: "value" } };
const typesResolve = {
  meta: noUnresolved.meta,
  create(context) {
    const visitors = noUnresolved.create(context);
    const typesOnly = (visit) => (node) => {
      if (node.importKind === "type" || node.exportKind === "type") visit(Object.create(node, AS_VALUE));
    };
    return {
      ImportDeclaration: typesOnly(visitors.ImportDeclaration),
      ExportNamedDeclaration: typesOnly(visitors.ExportNamedDeclaration),
      ExportAllDeclaration: typesOnly(visitors.ExportAllDeclaration),
    };
  },
};

const ROUTER_MESSAGE = `Only the routes (src/app) import expo-router: a screen gets its navigation through its props ${IMPORTS_RULE}.`;

// Where several entries match a file, the last one that sets a rule replaces the others' options.
module.exports = [
  {
    files: ["src/**", "config/**", "app.config.ts"],
    plugins: { boundaries: { rules: { "types-resolve": typesResolve } } },
    rules: {
      "import/no-restricted-paths": [
        "error",
        {
          basePath: ROOT,
          zones: BOUNDARIES.map(({ place, may }) => ({
            target: place,
            from: "../..",
            except: [...may, ...NPM_PACKAGES],
            message: `${place.join(" and ")} may not import it ${IMPORTS_RULE}.`,
          })),
        },
      ],
      "import/no-unresolved": "error",
      "boundaries/types-resolve": "error",
      "no-restricted-syntax": ["error", ...UNREADABLE_IMPORTS],
    },
  },
  {
    files: ["src/**"],
    ignores: ["src/app/**"],
    rules: {
      "no-restricted-imports": ["error", { patterns: [{ group: ["expo-router", "expo-router/*"], message: ROUTER_MESSAGE }] }],
      "no-restricted-syntax": [
        "error",
        ...UNREADABLE_IMPORTS,
        { selector: "ImportExpression[source.value=/^expo-router(\\u002F|$)/]", message: ROUTER_MESSAGE },
      ],
    },
  },
  {
    files: ["src/**"],
    ignores: ["src/app/**", "src/features/*/**", "src/session/**", "src/ui/**", "src/theme/**", "src/config/**", "src/clients.ts"],
    rules: { "no-restricted-syntax": ["error", { selector: "Program", message: `This file has no place in src/ ${PLACES_RULE}.` }] },
  },
  {
    files: ["src/**/*.{test,spec}.*"],
    rules: { "no-restricted-syntax": ["error", { selector: "Program", message: `A test lives in tests/ ${PLACES_RULE}.` }] },
  },
];
