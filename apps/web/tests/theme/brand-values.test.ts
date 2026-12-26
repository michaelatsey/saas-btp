import { formatHex, parse } from "culori";
import { describe, expect, it } from "vitest";

import type { Vars } from "../support/contrast";
import { readThemeItem } from "../support/theme";

const item = readThemeItem();

/** The colours of a block that do not give back exactly the hexadecimal value recorded for them. */
function drifted(vars: Vars, hex: Vars): string[] {
  const names = new Set([...Object.keys(vars), ...Object.keys(hex)]);
  names.delete("radius");
  return [...names].filter((name) => !vars[name] || !hex[name] || formatHex(parse(vars[name])) !== hex[name]);
}

describe.each(["light", "dark"] as const)("the brand's values in %s", (scheme) => {
  it("are given back exactly by the theme's oklch() values", () => {
    expect(drifted(item.cssVars[scheme], item.meta.hex[scheme])).toEqual([]);
  });
});

describe("the check itself", () => {
  const hex = { brand: "#d9962b" };

  it("fails a value that drifted, one that is not recorded and one that is missing", () => {
    expect(drifted({ brand: "oklch(0.7223 0.1397 73.647)" }, hex)).toEqual([]);
    expect(drifted({ brand: "oklch(0.73 0.1397 73.647)" }, hex)).toEqual(["brand"]);
    expect(drifted({ brand: "oklch(0.7223 0.1397 73.647)", info: "oklch(0.5 0 0)" }, hex)).toEqual(["info"]);
    expect(drifted({}, hex)).toEqual(["brand"]);
  });
});
