import { describe, expect, it } from "vitest";

import { check, NON_TEXT_RATIO, requirements, TEXT_RATIO } from "../support/contrast";
import { readThemeItem, resolved } from "../support/theme";

const item = readThemeItem();

describe.each(["light", "dark"] as const)("the theme's colours in %s", (scheme) => {
  const vars = resolved(item, scheme);

  it("declares the status pairs the rules need", () => {
    for (const name of ["success", "warning", "destructive"]) {
      expect(vars, name).toHaveProperty(name);
      expect(vars, `${name}-foreground`).toHaveProperty(`${name}-foreground`);
    }
  });

  it("meets every ratio of the field interface rules", () => {
    expect(check(vars)).toEqual([]);
  });

  it("measures the boundary tokens border and input on every surface", () => {
    const measured = requirements(vars).filter((r) => r.minimum === NON_TEXT_RATIO);
    for (const token of ["border", "input", "ring"]) {
      for (const surface of ["background", "card", "popover"]) {
        expect(measured).toContainEqual({ foreground: token, surface, minimum: NON_TEXT_RATIO });
      }
    }
  });
});

describe("the contrast check itself", () => {
  const passing = {
    background: "oklch(1 0 0)",
    foreground: "oklch(0.145 0 0)",
    card: "oklch(1 0 0)",
    popover: "oklch(1 0 0)",
    input: "oklch(0.5 0 0)",
  };

  it("passes a theme that meets the ratios", () => {
    expect(check(passing)).toEqual([]);
  });

  it("fails a text pair below 4.5:1", () => {
    const failures = check({ ...passing, primary: "oklch(0.6 0 0)", "primary-foreground": "oklch(0.75 0 0)" });
    expect(failures.map((f) => [f.foreground, f.surface, f.minimum])).toContainEqual([
      "primary-foreground",
      "primary",
      TEXT_RATIO,
    ]);
  });

  it("fails a boundary below 3:1", () => {
    const failures = check({ ...passing, input: "oklch(0.85 0 0)" });
    expect(failures.map((f) => [f.foreground, f.surface])).toContainEqual(["input", "background"]);
    expect(failures.every((f) => f.minimum === NON_TEXT_RATIO)).toBe(true);
  });

  it("composes a translucent boundary over its surface before measuring", () => {
    // Black at 15% over white is light grey, far below 3:1; opaque black would pass.
    const failures = check({ ...passing, border: "oklch(0 0 0 / 15%)" });
    expect(failures.map((f) => f.foreground)).toContain("border");
  });
});
