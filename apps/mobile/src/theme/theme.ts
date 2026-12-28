import { formatHex, parse, toGamut } from "culori";
import { createContext, useContext } from "react";

// The theme's values, read from the theme's only hand-written source, design/registry.json
// (ADR-ARCH-063), bundled with the application: a change to the item reaches the application at its
// next build without editing it. Nothing here copies a value.
//
// React Native draws hex, rgb(), hsl() and hwb() colours but not oklch()
// (https://reactnative.dev/docs/colors), so each oklch() value is mapped into the sRGB gamut and
// written as hex. The radius, which the item holds once in its light block (shadcn's :root), is
// converted from rem to density-independent pixels and shared by both modes. The item's fonts are
// the platform's system font, drawn by leaving fontFamily unset.
import registry from "../../../../design/registry.json";

export type Mode = "light" | "dark";

/** The colour keys the application draws. */
export const COLOUR_KEYS = [
  "background",
  "foreground",
  "card",
  "card-foreground",
  "primary",
  "primary-foreground",
  "muted",
  "muted-foreground",
  "border",
  "divider",
  "ring",
  "success",
  "success-foreground",
  "warning",
  "warning-foreground",
  "info",
  "info-foreground",
] as const;

export type ColourKey = (typeof COLOUR_KEYS)[number];

export type Theme = {
  mode: Mode;
  colours: Record<ColourKey, string>;
  /** The item's radius, in dp. */
  radius: number;
};

type Item = {
  name: string;
  cssVars: { theme?: Record<string, string>; light: Record<string, string>; dark: Record<string, string> };
};

/** One 1rem is 16 CSS pixels on the web; React Native draws the same value in dp. */
const REM = 16;

const toRgb = toGamut("rgb", "oklch");

/** A colour of the item as the hex React Native draws. A value culori cannot read throws. */
export function toNativeColour(value: string, name = "value"): string {
  const parsed = parse(value);
  if (!parsed) throw new Error(`design/registry.json: ${name} is not a colour: ${JSON.stringify(value)}`);
  if (parsed.alpha !== undefined && parsed.alpha < 1) {
    throw new Error(`design/registry.json: ${name} is translucent (${value}); the application draws opaque colours only.`);
  }
  return formatHex(toRgb(parsed));
}

/** The item's radius in dp: a rem value only. */
export function toNativeRadius(value: string | undefined): number {
  const match = value?.match(/^(\d+(?:\.\d+)?)rem$/);
  if (!match) throw new Error(`design/registry.json: radius must be in rem; it is ${JSON.stringify(value)}.`);
  return Number(match[1]) * REM;
}

/**
 * The font stack of each role of the item that the application maps, family by family. The body and
 * the headings are drawn in the platform's sans-serif system font, by leaving fontFamily unset: what each
 * stack resolves to on a phone without the first font's file, which issue #559 brings; the application draws no monospace text, so the
 * monospace stack is the item's as it stands. Every family of every stack is compared, in order: a
 * change to any of them, a fallback included, or a role not listed here, throws, so a font change
 * fails the tests until the application is changed to draw it.
 */
const MAPPED_FONTS: Record<string, readonly string[]> = {
  "font-sans": ["DM Sans", "ui-sans-serif", "system-ui", "sans-serif"],
  "font-heading": ["Instrument Sans", "ui-sans-serif", "system-ui", "sans-serif"],
  "font-mono": ["ui-monospace", "SFMono-Regular", "Menlo", "Consolas", "monospace"],
};

const families = (stack: string) => stack.split(",").map((f) => f.trim().replace(/^(["'])(.*)\1$/, "$2"));

export function checkFonts(fonts: Record<string, string> = {}): void {
  for (const [name, stack] of Object.entries(fonts)) {
    const mapped = MAPPED_FONTS[name];
    if (!mapped) throw new Error(`design/registry.json: ${name} is a font role the application does not draw.`);
    const given = families(stack);
    if (given.length !== mapped.length || given.some((family, i) => family !== mapped[i])) {
      throw new Error(
        `design/registry.json: ${name} is not the stack the application draws (${mapped.join(", ")}): ${JSON.stringify(stack)}.`,
      );
    }
  }
}

export function themeItem(source: { items: Item[] } = registry as { items: Item[] }): Item {
  const item = source.items.find((i) => i.name === "saas-btp-theme");
  if (!item) throw new Error("design/registry.json: no item saas-btp-theme.");
  return item;
}

export function buildThemes(item: Item = themeItem()): Record<Mode, Theme> {
  checkFonts(item.cssVars.theme);
  const lightRadius = item.cssVars.light.radius;
  const darkRadius = item.cssVars.dark.radius;
  if (darkRadius !== undefined && darkRadius !== lightRadius) {
    throw new Error(`design/registry.json: a dark radius (${darkRadius}) differs from the light one; the application reads one radius.`);
  }
  const radius = toNativeRadius(lightRadius);
  const build = (mode: Mode): Theme => {
    const vars = item.cssVars[mode];
    const colours = {} as Record<ColourKey, string>;
    for (const key of COLOUR_KEYS) {
      const value = vars[key];
      if (value === undefined) throw new Error(`design/registry.json: ${mode}.${key} is missing.`);
      colours[key] = toNativeColour(value, `${mode}.${key}`);
    }
    return { mode, colours, radius };
  };
  return { light: build("light"), dark: build("dark") };
}

export const themes = buildThemes();

/** The mode the screens draw in. src/app/_layout.tsx provides the device's colour scheme. */
export const ThemeModeContext = createContext<Mode>("light");

export function useTheme(): Theme {
  return themes[useContext(ThemeModeContext)];
}
