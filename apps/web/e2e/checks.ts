import AxeBuilder from "@axe-core/playwright";
import type { Page } from "@playwright/test";

import { boundaryRatio, clippedText, horizontalOverflow, iconRatio, interactive, settled, targetSizes, textSizes } from "./rules";

// The checks every screen's test makes, from the measurements of ./rules.ts.

/** axe-core on the page as it stands: its violations, and the colour contrasts it could not decide. */
export async function axeDefects(page: Page) {
  await settled(page);
  const axe = await new AxeBuilder({ page }).withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"]).analyze();
  return { violations: axe.violations, undecidedContrast: axe.incomplete.filter((r) => r.id === "color-contrast") };
}

/** Every rule a tool can check, on the page as it stands. */
export async function ruleDefects(page: Page): Promise<string[]> {
  const defects = [
    ...(await horizontalOverflow(page)),
    ...(await clippedText(page)),
    ...(await targetSizes(page)),
    ...(await textSizes(page)),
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
  for (const icon of await page.locator("[data-status-icon]").all()) {
    const { ratio, detail } = await iconRatio(icon);
    if (ratio < 3) defects.push(`status icon below 3:1: ${ratio.toFixed(2)} (${detail})`);
  }
  return defects;
}
