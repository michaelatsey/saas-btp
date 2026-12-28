import { blend, formatHex, parse, wcagContrast } from "culori";

// The contrast ratios of the field interface rules (design/field-interface-rules.md):
// 4.5:1 for text (WCAG 2.2 SC 1.4.3), 3:1 for a control's boundary, a focus indicator and an icon
// (SC 1.4.11).
export const TEXT_RATIO = 4.5;
export const NON_TEXT_RATIO = 3;

export type Vars = Record<string, string>;

export type Requirement = {
  foreground: string;
  surface: string;
  minimum: number;
};

export type Failure = Requirement & { ratio: number };

// The surfaces a token is drawn on.
const SURFACES = ["background", "card", "popover"];

// `border` and `sidebar-border` are quiet lines, as `divider` (ADR-ARCH-093): the edge of a control is `input`.
// Tokens drawn as a control's boundary, a focus indicator, a status or an action's fill: 3:1
// against every surface they are drawn on.
const NON_TEXT_TOKENS = [
  "input",
  "ring",
  "primary",
  "destructive",
  "success",
  "warning",
  "info",
];

/** The tokens that tell a status, each with its `-foreground` and its `-subtle` surface (rule 5). */
export const STATUSES = ["success", "warning", "destructive", "info"];

// Text drawn on more than its own paired surface. `foreground` on `muted` is a neutral badge.
const TEXT_ON_SURFACES: Record<string, string[]> = {
  foreground: ["muted", ...STATUSES.map((status) => `${status}-subtle`)],
  "muted-foreground": ["background", "card", "popover", "muted"],
  link: ["background", "card", "popover", "muted"],
  // The product's name above the statement.
  brand: ["background", "card", "popover", "muted"],
  ...Object.fromEntries(STATUSES.map((status) => [status, [`${status}-subtle`]])),
  // An error under its field, without a box.
  destructive: ["destructive-subtle", "background", "card"],
};

// The sidebar's own focus token, on the sidebar and on its current entry.
const SIDEBAR_NON_TEXT = ["sidebar-ring"];

/** Every requirement the rules set on a theme's colours, derived from the variables it declares. */
export function requirements(vars: Vars): Requirement[] {
  const out: Requirement[] = [];
  const has = (name: string) => name in vars;

  if (has("foreground") && has("background")) {
    out.push({ foreground: "foreground", surface: "background", minimum: TEXT_RATIO });
  }
  for (const name of Object.keys(vars)) {
    const pair = `${name}-foreground`;
    if (!name.endsWith("-foreground") && has(pair)) {
      out.push({ foreground: pair, surface: name, minimum: TEXT_RATIO });
    }
  }
  for (const [text, surfaces] of Object.entries(TEXT_ON_SURFACES)) {
    for (const surface of surfaces) {
      if (has(text) && has(surface)) {
        out.push({ foreground: text, surface, minimum: TEXT_RATIO });
      }
    }
  }
  for (const token of NON_TEXT_TOKENS) {
    for (const surface of SURFACES) {
      if (has(token) && has(surface)) {
        out.push({ foreground: token, surface, minimum: NON_TEXT_RATIO });
      }
    }
  }
  for (const token of SIDEBAR_NON_TEXT) {
    for (const surface of ["sidebar", "sidebar-accent"]) {
      if (has(token) && has(surface)) out.push({ foreground: token, surface, minimum: NON_TEXT_RATIO });
    }
  }
  return out;
}

/**
 * Composes a colour over the surface it is drawn on, then over the page's background when the
 * surface is itself translucent, so that what is measured is what is seen.
 */
export function opaque(value: string, under: string[]): string {
  const [first, ...rest] = [...under, value].map((v) => {
    const c = parse(v);
    if (!c) throw new Error(`not a colour: ${v}`);
    return c;
  });
  const hex = formatHex(blend([first, ...rest], "normal"));
  if (!hex) throw new Error(`cannot compose: ${[...under, value].join(" under ")}`);
  return hex;
}

export function ratio(foreground: string, surface: string, page: string): number {
  const bg = opaque(surface, [page]);
  const fg = opaque(foreground, [page, surface]);
  return wcagContrast(fg, bg);
}

/** The requirements a theme fails, with the ratio measured. */
export function check(vars: Vars, reqs: Requirement[] = requirements(vars)): Failure[] {
  const page = vars.background;
  if (!page) throw new Error("the theme declares no background");
  return reqs
    .map((r) => ({ ...r, ratio: ratio(vars[r.foreground], vars[r.surface], page) }))
    .filter((r) => r.ratio < r.minimum);
}
