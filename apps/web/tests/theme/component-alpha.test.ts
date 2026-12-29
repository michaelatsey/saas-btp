import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

import { describe, expect, it } from "vitest";

const SRC = fileURLToPath(new URL("../../src", import.meta.url));

// A boundary or a focus indicator drawn through an alpha (`ring-ring/50`, `border-input/40`,
// `outline-ring/50`, `dark:border-border/50`) is not the colour the contrast test measures: the
// tokens that draw them must be used opaque.
const TRANSLUCENT_BOUNDARY = /(?<![\w-])(?:ring|border|outline|ring-offset)-(?:ring|input|border|primary|destructive|success|warning|info|link|brand|foreground)\/\d+/;

function sources(dir: string): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((e) =>
    e.isDirectory() ? sources(join(dir, e.name)) : /\.(tsx?|css)$/.test(e.name) ? [join(dir, e.name)] : [],
  );
}

// shadcn/ui's files, kept as they ship for the pages after signing in (ADR-ARCH-093). What the other pages
// take from them is drawn opaque there, and measured on the page (e2e/checks.ts).
const SHIPPED = ["command.tsx", "dialog.tsx", "dropdown-menu.tsx", "input-group.tsx", "input.tsx", "popover.tsx", "textarea.tsx"].map((file) => join(SRC, "components/ui", file));

describe("boundaries and focus indicators are drawn as measured", () => {
  it("draws no boundary or focus token with an alpha in src/", () => {
    const found = sources(SRC).filter((file) => !SHIPPED.includes(file)).flatMap((file) =>
      readFileSync(file, "utf8")
        .split("\n")
        .filter((line) => TRANSLUCENT_BOUNDARY.test(line))
        .map((line) => `${file}: ${line.trim()}`),
    );
    expect(found).toEqual([]);
  });

  it("catches the forms it forbids", () => {
    expect(TRANSLUCENT_BOUNDARY.test("focus-visible:ring-ring/50")).toBe(true);
    expect(TRANSLUCENT_BOUNDARY.test("@apply border-border outline-ring/50;")).toBe(true);
    expect(TRANSLUCENT_BOUNDARY.test("aria-invalid:ring-destructive/20")).toBe(true);
    expect(TRANSLUCENT_BOUNDARY.test("border-info/40")).toBe(true);
    expect(TRANSLUCENT_BOUNDARY.test("focus-visible:ring-ring border-input")).toBe(false);
  });
});
