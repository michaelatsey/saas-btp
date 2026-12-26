import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

import type { Vars } from "./contrast";

// The theme's single hand-written source: one registry:theme item (ADR-ARCH-063).
export const REGISTRY_PATH = fileURLToPath(new URL("../../../../design/registry.json", import.meta.url));
export const THEME_ITEM = "saas-btp-theme";

export type ThemeItem = {
  name: string;
  type: string;
  cssVars: { theme?: Vars; light: Vars; dark: Vars };
  /** `hex`: the value the brand gives each colour, which the item's oklch() value must give back. */
  meta: { hex: { light: Vars; dark: Vars } };
};

export function readThemeItem(path = REGISTRY_PATH): ThemeItem {
  const registry = JSON.parse(readFileSync(path, "utf8")) as { items: ThemeItem[] };
  const items = registry.items.filter((i) => i.name === THEME_ITEM);
  if (items.length !== 1) throw new Error(`${path} must hold exactly one item ${THEME_ITEM}`);
  return items[0];
}

/** A theme's variables as the browser resolves them: `.dark` overrides `:root`. */
export function resolved(item: ThemeItem, scheme: "light" | "dark"): Vars {
  return scheme === "light" ? { ...item.cssVars.light } : { ...item.cssVars.light, ...item.cssVars.dark };
}
