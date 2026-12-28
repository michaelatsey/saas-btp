import { readFileSync } from "node:fs";
import { join } from "node:path";

import { formatHex, parse, toGamut, wcagContrast } from "culori";

import { buildThemes, checkFonts, COLOUR_KEYS, themes, toNativeColour, toNativeRadius } from "@/theme/theme";

// The theme the application draws is the conversion of design/registry.json, read here from the file
// itself, and every pair it draws meets the field interface rules' ratios (rule 2) as converted.
const REGISTRY = join(__dirname, "../../../design/registry.json");
const item = JSON.parse(readFileSync(REGISTRY, "utf8")).items.find((i: { name: string }) => i.name === "saas-btp-theme");
const toRgb = toGamut("rgb", "oklch");

describe("the theme comes from the registry item", () => {
  for (const mode of ["light", "dark"] as const) {
    it(`converts every colour the application draws, ${mode}`, () => {
      for (const key of COLOUR_KEYS) {
        const source = item.cssVars[mode][key];
        expect(source).toBeDefined();
        expect(themes[mode].colours[key]).toBe(formatHex(toRgb(parse(source)!)));
        expect(themes[mode].colours[key]).toMatch(/^#[0-9a-f]{6}$/);
        // The conversion draws the brand's own value, as the item records it.
        expect(themes[mode].colours[key]).toBe(item.meta.hex[mode][key]);
      }
    });
  }

  it("reads the radius once, from the light block, for both modes", () => {
    expect(themes.light.radius).toBe(toNativeRadius(item.cssVars.light.radius));
    expect(themes.dark.radius).toBe(themes.light.radius);
    // A dark radius, if the item ever holds one, must equal the light one: never silently ignored.
    const dark = item.cssVars.dark.radius;
    expect(dark === undefined || dark === item.cssVars.light.radius).toBe(true);
    const differing = structuredClone(item);
    differing.cssVars.dark.radius = "0.25rem";
    expect(() => buildThemes(differing)).toThrow(/dark radius/);
  });

  it("follows a change of the item without editing the application", () => {
    const changed = structuredClone(item);
    changed.cssVars.light.primary = "oklch(0.5 0.2 260)";
    changed.cssVars.light.radius = "1rem";
    const rebuilt = buildThemes(changed);
    expect(rebuilt.light.colours.primary).toBe(formatHex(toRgb(parse("oklch(0.5 0.2 260)")!)));
    expect(rebuilt.light.colours.primary).not.toBe(themes.light.colours.primary);
    expect(rebuilt.light.radius).toBe(16);
  });

  it("refuses what it cannot draw", () => {
    expect(() => toNativeColour("not-a-colour")).toThrow(/not a colour/);
    expect(() => toNativeColour("oklch(1 0 0 / 10%)")).toThrow(/translucent/);
    expect(() => toNativeRadius("10px")).toThrow(/rem/);
    expect(() => checkFonts({ "font-sans": "Inter, sans-serif" })).toThrow(/font-sans is not the stack the application draws/);
    // A system family the application would not draw for that role fails too.
    expect(() => checkFonts({ "font-heading": "ui-monospace, monospace" })).toThrow(/font-heading is not the stack/);
    expect(() => checkFonts({ "font-serif": "ui-serif, serif" })).toThrow(/font role the application does not draw/);
    // A change to a fallback family only, or one family added or removed, fails too.
    expect(() => checkFonts({ "font-sans": "DM Sans, ui-sans-serif, Inter, sans-serif" })).toThrow(/font-sans is not the stack/);
    expect(() => checkFonts({ "font-mono": "ui-monospace, SFMono-Regular, Menlo, Fira Code, monospace" })).toThrow(/font-mono is not the stack/);
    expect(() => checkFonts({ "font-heading": "Instrument Sans, ui-sans-serif, system-ui" })).toThrow(/font-heading is not the stack/);
    expect(() => checkFonts({ "font-sans": "DM Sans, ui-sans-serif, system-ui, sans-serif, Inter" })).toThrow(/font-sans is not the stack/);
    // Quotes and spaces around a family are not a change.
    expect(() => checkFonts({ "font-sans": " 'DM Sans' ,ui-sans-serif,system-ui,  \"sans-serif\"" })).not.toThrow();
    const missing = structuredClone(item);
    delete missing.cssVars.dark.success;
    expect(() => buildThemes(missing)).toThrow(/dark.success is missing/);
  });

  // The item names the design's fonts, which the web application and the identity host draw (ADR-ARCH-092).
  // This application draws both in the platform's system font until issue #559 gives it their files.
  it("knows the item's fonts, drawn here in the platform's system font", () => {
    expect(() => checkFonts(item.cssVars.theme)).not.toThrow();
  });
});

describe("the converted pairs meet rule 2", () => {
  for (const mode of ["light", "dark"] as const) {
    const c = themes[mode].colours;
    it(`text at 4.5:1, ${mode}`, () => {
      const pairs: [string, string][] = [
        ["foreground", "background"],
        ["card-foreground", "card"],
        ["muted-foreground", "background"],
        ["muted-foreground", "card"],
        ["primary-foreground", "primary"],
        ["success-foreground", "success"],
        ["warning-foreground", "warning"],
        ["info-foreground", "info"],
      ];
      for (const [fg, bg] of pairs) {
        expect([fg, bg, wcagContrast(c[fg as keyof typeof c], c[bg as keyof typeof c])]).toEqual([fg, bg, expect.any(Number)]);
        expect(wcagContrast(c[fg as keyof typeof c], c[bg as keyof typeof c])).toBeGreaterThanOrEqual(4.5);
      }
    });

    it(`boundaries, focus indicator and icons at 3:1, ${mode}`, () => {
      for (const surface of ["background", "card"] as const) {
        for (const edge of ["border", "ring", "primary"] as const) {
          expect(wcagContrast(c[edge], c[surface])).toBeGreaterThanOrEqual(3);
        }
      }
      expect(wcagContrast(c["success-foreground"], c.success)).toBeGreaterThanOrEqual(3);
      expect(wcagContrast(c["warning-foreground"], c.warning)).toBeGreaterThanOrEqual(3);
      expect(wcagContrast(c["info-foreground"], c.info)).toBeGreaterThanOrEqual(3);
    });
  }
});
