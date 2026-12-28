import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

import { expect, it } from "vitest";

import { readThemeItem } from "../support/theme";

const css = readFileSync(fileURLToPath(new URL("../../src/components/fonts/fonts.css", import.meta.url)), "utf8").replace(/\/\*[\s\S]*?\*\//g, "");
const faces = [...css.matchAll(/@font-face\s*\{([^}]*)\}/g)].map(([, body]) => body);
const read = (face: string, property: string) => face.match(new RegExp(`${property}:\\s*([^;]+);`))?.[1].replaceAll('"', "");

it("the fonts served are the ones the theme names first, and no other", () => {
  const { theme } = readThemeItem().cssVars;
  const named = [theme!["font-sans"], theme!["font-heading"]].map((stack) => stack.split(",")[0].replaceAll('"', "").trim());
  expect(faces.map((face) => read(face, "font-family"))).toEqual(named);
});

it("each font is a file of this application, and holds back no text while it loads", () => {
  expect([...css.matchAll(/url\(([^)]*)\)/g)].map(([, url]) => url)).toEqual(['"./dm-sans.woff2"', '"./instrument-sans.woff2"']);
  expect(css).not.toContain("@import");
  expect(faces.map((face) => read(face, "font-display"))).toEqual(["swap", "swap"]);
});
