import { describe, expect, it } from "vitest";

import { check, NON_TEXT_RATIO, ratio, requirements, STATUSES, TEXT_RATIO } from "../support/contrast";
import { readThemeItem, resolved } from "../support/theme";

const item = readThemeItem();

describe.each(["light", "dark"] as const)("the theme's colours in %s", (scheme) => {
  const vars = resolved(item, scheme);

  // Read from the scheme's own block: a token missing from `dark` would take its light value.
  it("declares every token the rules name", () => {
    const own = Object.keys(item.cssVars[scheme]);
    for (const status of STATUSES) {
      expect(own).toEqual(expect.arrayContaining([status, `${status}-foreground`, `${status}-subtle`]));
    }
    expect(own).toEqual(expect.arrayContaining(["brand", "brand-foreground", "link", "divider"]));
  });

  it("meets every ratio of the field interface rules", () => {
    expect(check(vars)).toEqual([]);
  });

  it("tells the menu from the page, and its current entry from the menu", () => {
    expect(vars.sidebar).toBe(vars[scheme === "light" ? "muted" : "card"]);
    // shadcn/ui's own light sidebar and entry are at 1.05 from each other.
    expect(ratio(vars["sidebar-accent"], vars.sidebar, vars.background)).toBeGreaterThan(1.1);
    expect(ratio(vars.sidebar, vars.background, vars.background)).toBeGreaterThan(1.05);
  });

  it("measures the boundary token input and the focus on every surface", () => {
    const measured = requirements(vars).filter((r) => r.minimum === NON_TEXT_RATIO);
    for (const token of ["input", "ring"]) {
      for (const surface of ["background", "card", "popover"]) {
        expect(measured).toContainEqual({ foreground: token, surface, minimum: NON_TEXT_RATIO });
      }
    }
  });

  it("measures the brand, the links, and each status on its pair and its subtle surface", () => {
    const measured = requirements(vars);
    const text = [
      ["brand-foreground", "brand"],
      ["foreground", "muted"],
      ...["background", "card", "popover", "muted"].map((surface) => ["link", surface]),
      ...["background", "card", "popover", "muted"].map((surface) => ["brand", surface]),
      ["destructive", "background"],
      ["destructive", "card"],
      ...STATUSES.flatMap((status) => [
        [`${status}-foreground`, status],
        [status, `${status}-subtle`],
        ["foreground", `${status}-subtle`],
      ]),
    ];
    for (const [foreground, surface] of text) {
      expect(measured).toContainEqual({ foreground, surface, minimum: TEXT_RATIO });
    }
    for (const surface of ["background", "card", "popover"]) {
      expect(measured).toContainEqual({ foreground: "info", surface, minimum: NON_TEXT_RATIO });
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

  it.each([
    ["a link too light for its surface", { link: "oklch(0.75 0 0)" }, "link", "background"],
    ["a status too close to its subtle surface", { info: "oklch(0.7 0 0)", "info-subtle": "oklch(0.95 0 0)" }, "info", "info-subtle"],
    ["the brand as a text", { brand: "oklch(0.7 0 0)" }, "brand", "background"],
    ["an error under its field", { destructive: "oklch(0.65 0 0)" }, "destructive", "card"],
    ["the text of the brand's surface", { brand: "oklch(0.7 0 0)", "brand-foreground": "oklch(1 0 0)" }, "brand-foreground", "brand"],
    ["the text of a neutral badge", { muted: "oklch(0.4 0 0)" }, "foreground", "muted"],
  ])("fails %s", (_, wrong, foreground, surface) => {
    const failures = check({ ...passing, ...wrong } as Record<string, string>);
    expect(failures.map((f) => [f.foreground, f.surface, f.minimum])).toContainEqual([foreground, surface, TEXT_RATIO]);
  });

  it("composes a translucent boundary over its surface before measuring", () => {
    // Black at 15% over white is light grey, far below 3:1; opaque black would pass.
    const failures = check({ ...passing, input: "oklch(0 0 0 / 15%)" });
    expect(failures.map((f) => f.foreground)).toContain("input");
  });
});
