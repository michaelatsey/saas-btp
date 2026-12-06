import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

import { describe, expect, it } from "vitest";

import { hardCodedColours, LITERAL, NAMED_IN_CSS_VALUE } from "../support/colours";
import { readThemeItem, type ThemeItem } from "../support/theme";

const STYLESHEET = fileURLToPath(new URL("../../src/app/globals.css", import.meta.url));

type Declaration = { block: string; property: string; value: string };

/**
 * Every declaration of the stylesheet, in every block however nested (`@layer base { body { } }`)
 * and however often a selector repeats, with the selector of the block that holds it. Comments are
 * removed first. An `@apply` inside a block is kept, as the property `@apply`; other at-rule
 * statements (`@import`, `@custom-variant`) are not declarations.
 */
export function declarations(css: string): Declaration[] {
  const text = css.replace(/\/\*[\s\S]*?\*\//g, "");
  const out: Declaration[] = [];
  const stack: string[] = [];
  let buffer = "";
  const statement = () => {
    const s = buffer.trim();
    buffer = "";
    if (!stack.length || !s) return;
    const apply = s.match(/^@apply\s+([\s\S]+)$/);
    if (apply) {
      out.push({ block: stack[stack.length - 1], property: "@apply", value: apply[1].trim() });
      return;
    }
    if (s.startsWith("@")) return;
    const m = s.match(/^(--[\w-]+|[a-z-]+)\s*:\s*([\s\S]+)$/);
    if (m) out.push({ block: stack[stack.length - 1], property: m[1], value: m[2].trim() });
  };
  for (const ch of text) {
    if (ch === "{") {
      stack.push(buffer.trim());
      buffer = "";
    } else if (ch === ";") {
      statement();
    } else if (ch === "}") {
      statement();
      stack.pop();
    } else {
      buffer += ch;
    }
  }
  return out;
}

// The radius scale `shadcn init` 4.24.1 (style base-nova) generated in @theme inline: each step a
// fixed multiple of the item's `--radius`. The item holds `--radius` only; these lines are wiring.
const RADIUS_SCALE: Record<string, string> = {
  "radius-sm": "calc(var(--radius) * 0.6)",
  "radius-md": "calc(var(--radius) * 0.8)",
  "radius-lg": "var(--radius)",
  "radius-xl": "calc(var(--radius) * 1.4)",
  "radius-2xl": "calc(var(--radius) * 1.8)",
  "radius-3xl": "calc(var(--radius) * 2.2)",
  "radius-4xl": "calc(var(--radius) * 2.6)",
};

/**
 * Every line `@theme inline` must hold, with its exact value, as the item and `shadcn add` give it:
 * each colour token `<x>` of the item exposed as `--color-<x>: var(--<x>)`, the item's fonts, and
 * the radius scale.
 */
export function expectedThemeInline(item: ThemeItem): Record<string, string> {
  const expected: Record<string, string> = { ...RADIUS_SCALE, ...(item.cssVars.theme ?? {}) };
  for (const name of Object.keys(item.cssVars.light)) {
    if (name !== "radius") expected[`color-${name}`] = `var(--${name})`;
  }
  return expected;
}

/**
 * The values of a stylesheet that are not the item's:
 * - every `:root` and `.dark` variable must be the item's, with the item's value;
 * - `@theme inline` holds exactly the lines of `expectedThemeInline`, each with its exact value: a
 *   line edited, added or removed by hand is stray;
 * - no other block declares a variable, a font (`font-family`, `font`), or a colour: literal, named,
 *   or a Tailwind palette class in an `@apply`.
 */
export function strayValues(css: string, item: ThemeItem): string[] {
  const stray: string[] = [];
  const scopes: Record<string, Record<string, string>> = { ":root": item.cssVars.light, ".dark": item.cssVars.dark };
  const themeInline = expectedThemeInline(item);
  const seen = new Set<string>();
  for (const { block, property, value } of declarations(css)) {
    const name = property.slice(2);
    const found = `${block} ${property}: ${value}`;
    if (block in scopes) {
      if (!property.startsWith("--") || scopes[block][name] !== value) stray.push(found);
    } else if (block === "@theme inline") {
      if (!property.startsWith("--") || themeInline[name] !== value) stray.push(found);
      seen.add(name);
    } else if (property === "@apply") {
      if (hardCodedColours(value).length) stray.push(`${block} @apply ${value}`);
    } else if (
      property.startsWith("--") ||
      property === "font-family" ||
      property === "font" ||
      LITERAL.test(value) ||
      NAMED_IN_CSS_VALUE.test(value)
    ) {
      stray.push(found);
    }
  }
  for (const name of Object.keys(themeInline)) {
    if (!seen.has(name)) stray.push(`@theme inline --${name}: missing`);
  }
  return stray;
}

describe("the stylesheet's values come from the registry item only", () => {
  const item = readThemeItem();

  it("declares no value the item does not hold", () => {
    expect(strayValues(readFileSync(STYLESHEET, "utf8"), item)).toEqual([]);
  });

  it("fails a hand-written value added to the stylesheet", () => {
    const css = readFileSync(STYLESHEET, "utf8").replace(":root {", ":root {\n  --brand: oklch(0.5 0.2 30);");
    expect(strayValues(css, item)).toContain(":root --brand: oklch(0.5 0.2 30)");
  });

  it("fails a second :root block appended to the stylesheet", () => {
    const css = `${readFileSync(STYLESHEET, "utf8")}\n:root {\n  --brand: oklch(0.5 0.2 30);\n}\n`;
    expect(strayValues(css, item)).toContain(":root --brand: oklch(0.5 0.2 30)");
  });

  it("fails a colour written in a rule of its own, @layer base included", () => {
    const css = readFileSync(STYLESHEET, "utf8").replace("  body {\n", "  body {\n    background: #fafafa;\n");
    expect(strayValues(css, item)).toContain("body background: #fafafa");
  });

  it("fails a declaration that follows a comment", () => {
    const css = readFileSync(STYLESHEET, "utf8").replace(":root {", ":root {\n  /* note */ --brand: oklch(0.5 0.2 30);");
    expect(strayValues(css, item)).toContain(":root --brand: oklch(0.5 0.2 30)");
  });

  it("fails a palette colour applied in a rule of its own", () => {
    const css = readFileSync(STYLESHEET, "utf8").replace("    @apply bg-background text-foreground;", "    @apply bg-red-500 text-foreground;");
    expect(strayValues(css, item)).toContain("body @apply bg-red-500 text-foreground");
  });

  it("fails a named colour written in a rule of its own", () => {
    const css = readFileSync(STYLESHEET, "utf8").replace("  body {\n", "  body {\n    color: red;\n");
    expect(strayValues(css, item)).toContain("body color: red");
  });

  it("fails a font written through the font shorthand", () => {
    const css = readFileSync(STYLESHEET, "utf8").replace("  body {\n", "  body {\n    font: 16px Georgia;\n");
    expect(strayValues(css, item)).toContain("body font: 16px Georgia");
  });

  it("fails a radius multiplier edited by hand in @theme inline", () => {
    const css = readFileSync(STYLESHEET, "utf8").replace("--radius-xl: calc(var(--radius) * 1.4);", "--radius-xl: calc(var(--radius) * 2.4);");
    expect(strayValues(css, item)).toContain("@theme inline --radius-xl: calc(var(--radius) * 2.4)");
  });

  it("fails a colour utility mapped to another token in @theme inline", () => {
    const css = readFileSync(STYLESHEET, "utf8").replace("--color-primary: var(--primary);", "--color-primary: var(--secondary);");
    expect(strayValues(css, item)).toContain("@theme inline --color-primary: var(--secondary)");
  });

  it("fails a line of @theme inline removed by hand", () => {
    const css = readFileSync(STYLESHEET, "utf8").replace("  --radius-md: calc(var(--radius) * 0.8);\n", "");
    expect(strayValues(css, item)).toContain("@theme inline --radius-md: missing");
  });

  it("fails a hand-written font outside the item", () => {
    const css = readFileSync(STYLESHEET, "utf8").replace("@theme inline {", "@theme inline {\n  --font-display: Georgia, serif;");
    expect(strayValues(css, item)).toContain("@theme inline --font-display: Georgia, serif");
  });
});
