import { describe, expect, it } from "vitest";

import { MAX_NAME_LENGTH, measureName, sameName } from "../../src/lib/declared-name";

// The measure of a declared name at the limits of BP001-R7, with the cases of the API's own tests
// (SaasBtp.Access.Domain.Tests, NameTests.cs): the page must tell a person what the API will.

/** The white space of Unicode's PropList.txt (18.0.0), as BP-001 contract.md §2 names it. */
const WHITE_SPACE = [
  0x09, 0x0a, 0x0b, 0x0c, 0x0d, 0x20, 0x85, 0xa0, 0x1680, 0x2000, 0x2001, 0x2002, 0x2003, 0x2004, 0x2005, 0x2006, 0x2007, 0x2008, 0x2009, 0x200a,
  0x2028, 0x2029, 0x202f, 0x205f, 0x3000,
].map((code) => String.fromCodePoint(code));

const defect = (text: string) => measureName(text).defect;

describe("BP001_R7 the measure of a name", () => {
  it("knows the 25 white space characters", () => expect(new Set(WHITE_SPACE).size).toBe(25));

  it.each(WHITE_SPACE.map((space) => [space.codePointAt(0)!.toString(16), space]))("removes U+%s around a name, alone counts it as missing, and keeps it inside", (_, space) => {
    expect(measureName(`${space}${space}Kouassi${space}BTP${space}`)).toEqual({ trimmed: `Kouassi${space}BTP`, length: 11, defect: undefined });
    expect(defect(space.repeat(3))).toBe("missing");
    expect(defect(`${space}${"a".repeat(200)}${space}`)).toBeUndefined();
  });

  it("takes no other character for white space", () => {
    const all: string[] = [];
    for (let code = 0; code <= 0x10ffff; code++) {
      if (code >= 0xd800 && code <= 0xdfff) continue;
      const character = String.fromCodePoint(code);
      if (measureName(character).defect === "missing") all.push(character);
    }
    expect(all).toEqual(WHITE_SPACE);
  });

  it.each(["", " ", "   ", "\t", "\u00A0", "\t\u00A0 \r\n"])("%j is missing", (text) => expect(defect(text)).toBe("missing"));

  it.each(["\u200B", "\uFEFF"])("a zero-width character alone, %j, is a name", (text) => {
    expect(measureName(text)).toEqual({ trimmed: text, length: 1, defect: undefined });
  });

  it("keeps the zero-width characters at the ends", () => {
    expect(measureName("\t\u00A0\u200BKouassi  BTP\uFEFF\u00A0\t").trimmed).toBe("\u200BKouassi  BTP\uFEFF");
  });

  it("accepts 200 characters once trimmed, and refuses 201 with their count", () => {
    expect(MAX_NAME_LENGTH).toBe(200);
    expect(measureName(`\t\u00A0 ${"a".repeat(200)} \u00A0\t`)).toMatchObject({ length: 200, defect: undefined });
    expect(measureName("a".repeat(201))).toMatchObject({ length: 201, defect: "too-long" });
  });

  it("counts zero-width padding", () => expect(measureName(`\u200B${"a".repeat(199)}\uFEFF`)).toMatchObject({ length: 201, defect: "too-long" }));

  it("counts a character of two UTF-16 units once", () => {
    const name = "\u{1F600}".repeat(200);
    expect(name).toHaveLength(400);
    expect(measureName(name)).toEqual({ trimmed: name, length: 200, defect: undefined });
    expect(measureName(`${name}\u{1F600}`)).toMatchObject({ length: 201, defect: "too-long" });
  });

  it("counts a letter with a separate accent twice, and normalizes nothing", () => {
    expect(measureName("e\u0301".repeat(101))).toMatchObject({ length: 202, defect: "too-long" });
    expect(measureName("Se\u0301ge").trimmed).toBe("Se\u0301ge");
  });

  it("measures a long run of white space inside a name without delay", () => {
    const started = performance.now();
    expect(defect(`a${" ".repeat(300_000)}b`)).toBe("too-long");
    expect(performance.now() - started).toBeLessThan(1000);
  });
});

it("two names are the same but for the white space around them", () => {
  expect(sameName(" Kouassi BTP\u0085", "Kouassi BTP")).toBe(true);
  expect(sameName("Kouassi BTP", "Kouassi  BTP")).toBe(false);
  expect(sameName("\uFEFFKouassi BTP", "Kouassi BTP")).toBe(false);
});
