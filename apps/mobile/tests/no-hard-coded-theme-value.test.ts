import { readdirSync, readFileSync, statSync } from "node:fs";
import { join, relative } from "node:path";

// No colour or radius of the theme is written by hand in the application (#313, Done when): every one
// comes from design/registry.json through src/theme/theme.ts.
const ROOT = join(__dirname, "..");
const SOURCES = ["src", "config", "app.config.ts"];

const NAMED = ["white", "black", "red", "green", "blue", "yellow", "orange", "gray", "grey", "transparent", "purple", "pink"];
const PATTERNS: [string, RegExp][] = [
  ["hex colour", /#[0-9a-fA-F]{3,8}\b/],
  ["functional colour", /\b(?:rgba?|hsla?|hwb|oklch|oklab|lab|lch|color)\(/],
  ["named colour", new RegExp(`["'\`](?:${NAMED.join("|")})["'\`]`, "i")],
  ["numeric borderRadius", /border\w*Radius\s*:\s*\d/],
];

function files(path: string): string[] {
  const full = join(ROOT, path);
  if (statSync(full).isFile()) return [full];
  return readdirSync(full).flatMap((entry) => files(join(path, entry)));
}

export function defects(source: string): string[] {
  // Comments only: a `//` at the start of a line or after a space, so a URL's `https://` stays code.
  const code = source.replace(/(^|\s)\/\/.*$/gm, "$1").replace(/\/\*[\s\S]*?\*\//g, "");
  return PATTERNS.filter(([, re]) => re.test(code)).map(([name]) => name);
}

describe("no theme value written by hand", () => {
  it("finds none in the application's sources", () => {
    const found = SOURCES.flatMap(files)
      .filter((f) => /\.(ts|tsx|js)$/.test(f))
      .flatMap((f) => defects(readFileSync(f, "utf8")).map((d) => `${relative(ROOT, f)}: ${d}`));
    expect(found).toEqual([]);
  });

  it("would catch each kind", () => {
    expect(defects('const a = { color: "#fff" };')).toEqual(["hex colour"]);
    expect(defects('const a = { color: "rgb(0, 0, 0)" };')).toEqual(["functional colour"]);
    expect(defects('const a = { color: "white" };')).toEqual(["named colour"]);
    expect(defects("const a = { borderRadius: 10 };")).toEqual(["numeric borderRadius"]);
    expect(defects("const a = { borderTopLeftRadius: 8 };")).toEqual(["numeric borderRadius"]);
    expect(defects('const a = { uri: "https://x", color: "#ff0000" };')).toEqual(["hex colour"]);
    expect(defects('// color: "#ff0000"\nconst a = 1; // "#00ff00"')).toEqual([]);
  });
});
