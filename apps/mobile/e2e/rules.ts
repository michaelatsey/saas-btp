import { readFileSync } from "node:fs";
import { join } from "node:path";

import { AxeBuilder } from "@axe-core/playwright";
import type { Locator, Page } from "@playwright/test";
import { formatHex, parse, toGamut } from "culori";

// The web application's measurements of the field interface rules, reused as they are.
import { boundaryRatio, clippedText, compose, contrast, horizontalOverflow, interactive, settled, surfaceBehind, targetSizes, textSizes } from "../../web/e2e/rules";

// The checks every screen of the field application goes through.

const REGISTRY = join(__dirname, "../../../design/registry.json");
const item = JSON.parse(readFileSync(REGISTRY, "utf8")).items.find((i: { name: string }) => i.name === "saas-btp-theme");
const toRgb = toGamut("rgb", "oklch");
/** The theme's value for a scheme, converted from the registry item. */
export const themeColour = (scheme: "light" | "dark", key: string) => formatHex(toRgb(parse(item.cssVars[scheme][key])!));

/**
 * Cuts the network: Playwright's emulation, then the `change` event NetInfo's web implementation reads
 * `navigator.onLine` on, which the emulation does not fire.
 */
export async function goOffline(page: Page) {
  await page.context().setOffline(true);
  await page.evaluate(() => (navigator as Navigator & { connection?: EventTarget }).connection?.dispatchEvent(new Event("change")));
}

/** The colour the screen is drawn on. */
export async function screenBackground(page: Page): Promise<string> {
  return compose(
    await page.getByTestId("content").evaluate((el) => {
      for (let n: Element | null = el; n; n = n.parentElement) {
        const c = getComputedStyle(n).backgroundColor;
        if (c !== "rgba(0, 0, 0, 0)") return c;
      }
      return "";
    }),
  );
}

/** An icon's drawn colour: the computed stroke of its SVG shapes (lucide draws strokes, no fill). */
async function iconStrokeRatio(icon: Locator): Promise<{ ratio: number; detail: string }> {
  await settled(icon.page());
  const surface = await surfaceBehind(icon);
  const strokes = await icon.evaluate((svg) =>
    Array.from(svg.querySelectorAll("path, circle, line, polyline, rect")).map((shape) => getComputedStyle(shape).stroke),
  );
  if (!strokes.length) return { ratio: 0, detail: "no shape drawn" };
  const ratios = strokes.map((s) => contrast(compose(s, [surface]), surface));
  return { ratio: Math.min(...ratios), detail: `${strokes.join(" | ")} on ${surface}` };
}

/** The field application's additions (design/field-interface-rules.md, "The field application"). */
async function fieldDefects(page: Page, primary: Locator): Promise<string[]> {
  const defects: string[] = [];
  const viewport = page.viewportSize()!;
  const box = (await primary.boundingBox())!;
  const container = (await page.getByTestId("bottom-actions").boundingBox())!;
  if (box.height < 56) defects.push(`primary action under 56 high: ${box.height}`);
  if (Math.abs(box.width - (container.width - 32)) > 1) defects.push(`primary action not full width: ${box.width} in ${container.width}`);
  if (container.y + container.height < viewport.height - 1) defects.push(`primary action not at the bottom: ends at ${container.y + container.height}`);
  const content = (await page.getByTestId("content").boundingBox())!;
  if (box.y < content.y + content.height - 1) defects.push("primary action not below the content");
  for (const icon of await page.locator('[data-testid$="-icon"]').all()) {
    const b = (await icon.boundingBox())!;
    if (b.width !== 24 || b.height !== 24) defects.push(`icon not 24: ${b.width}x${b.height}`);
  }
  const small = await page.evaluate(() =>
    Array.from(document.body.querySelectorAll<HTMLElement>("*"))
      .filter((el) => el.checkVisibility({ visibilityProperty: true }))
      .filter((el) => Array.from(el.childNodes).some((n) => n.nodeType === Node.TEXT_NODE && n.textContent?.trim()))
      .filter((el) => parseFloat(getComputedStyle(el).fontSize) < 18)
      .map((el) => `${el.textContent?.trim()} (${getComputedStyle(el).fontSize})`),
  );
  for (const s of small) defects.push(`text under 18px: ${s}`);
  return defects;
}

/** Every rule a tool can check on the screen as it stands, its one primary action given. */
export async function ruleDefects(page: Page, primary: Locator): Promise<string[]> {
  const defects = [
    ...(await horizontalOverflow(page)),
    ...(await clippedText(page)),
    ...(await targetSizes(page)),
    ...(await textSizes(page)),
    ...(await fieldDefects(page, primary)),
  ];
  for (const control of await interactive(page).all()) {
    const name = (await control.textContent())?.trim();
    const atRest = await boundaryRatio(control);
    if (atRest.ratio < 3) defects.push(`boundary at rest below 3:1: ${name} ${atRest.ratio.toFixed(2)} (${atRest.detail})`);
    await control.hover();
    const hovered = await boundaryRatio(control);
    if (hovered.ratio < 3) defects.push(`boundary on hover below 3:1: ${name} ${hovered.ratio.toFixed(2)} (${hovered.detail})`);
    await page.mouse.move(0, 0);
  }
  for (const icon of await page.locator('[data-testid$="-icon"]').all()) {
    const { ratio, detail } = await iconStrokeRatio(icon);
    if (ratio < 3) defects.push(`status icon below 3:1: ${ratio.toFixed(2)} (${detail})`);
  }
  return defects;
}

export async function axeDefects(page: Page) {
  await settled(page);
  const axe = await new AxeBuilder({ page }).withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"]).analyze();
  return { violations: axe.violations, undecidedContrast: axe.incomplete.filter((r) => r.id === "color-contrast") };
}
