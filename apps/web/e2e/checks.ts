import AxeBuilder from "@axe-core/playwright";
import { expect, type Page } from "@playwright/test";

import { boundaryRatio, clippedText, horizontalOverflow, iconRatio, interactive, lineLengths, settled, targetSizes, textSizes } from "./rules";

// The checks every screen's test makes, from the measurements of ./rules.ts.

/** axe-core on the page as it stands, or on what `within` names: its violations, and the colour contrasts it could not decide. */
export async function axeDefects(page: Page, within = "html") {
  await settled(page);
  const axe = await new AxeBuilder({ page }).include(within).withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"]).analyze();
  return { violations: axe.violations, undecidedContrast: axe.incomplete.filter((r) => r.id === "color-contrast") };
}

/** Every rule a tool can check, on the page as it stands. */
export async function ruleDefects(page: Page): Promise<string[]> {
  const defects = [
    ...(await horizontalOverflow(page)),
    ...(await clippedText(page)),
    ...(await targetSizes(page)),
    ...(await textSizes(page)),
    ...(await lineLengths(page)),
  ];
  for (const control of await interactive(page).all()) {
    // A menu's item is told by its text, in the menu's own edge: it has no boundary of its own.
    if ((await control.getAttribute("role")) === "menuitem") continue;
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

/** The one button that opens the person's account, in the header of the first page. */
export const accountButton = (page: Page) => page.getByRole("button", { name: "Votre compte", exact: true });

/** Opens the account's menu, once the page answers. */
export async function openAccount(page: Page) {
  // Not one that is closing.
  const menu = page.locator('[role="menu"][data-open]');
  await expect(async () => {
    if (!(await menu.isVisible())) await accountButton(page).click();
    await expect(menu).toBeVisible({ timeout: 500 });
  }).toPass();
  await settled(page);
  return menu;
}

/** Chooses an action of the account's menu. */
export async function choose(page: Page, action: "Se déconnecter" | "Déconnecter mes autres appareils") {
  await (await openAccount(page)).getByRole("menuitem", { name: action, exact: true }).click();
}
