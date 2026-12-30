import { describe, expect, it } from "vitest";

import { initialsOf } from "../../src/lib/initials";

describe("the initials of a company's name", () => {
  it.each([
    ["Entreprise de test", "ET"],
    ["Kouadio BTP", "KB"],
    ["Rocelis", "R"],
    ["  bâtiments   du nord ", "BN"],
    ["écluses et ouvrages", "ÉO"],
    // An accent written as a character of its own.
    ["e\u0301cluses", "É"],
    ["3D Construction", "3C"],
    // One character each, even where the capital of a letter is several.
    ["ﬃ ﬄ", "FF"],
    ["ßtahl ǆ", "SD"],
    ["Martin & Fils", "MF"],
    ["Martin (Fils)", "MF"],
    ["L'Atelier & ", "L"],
    ["& - !", undefined],
    ["", undefined],
  ])("%j: %j", (name, initials) => expect(initialsOf(name)).toBe(initials));
});
