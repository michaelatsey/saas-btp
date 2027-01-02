import { DatabaseSync } from "node:sqlite";

import AxeBuilder from "@axe-core/playwright";
import { type BrowserContext, expect, type Page, test } from "@playwright/test";

import { addressOf } from "../src/lib/company-address";
import { companyOf } from "../tests/support/fake-identifiers.mjs";
import { boundaryRatio, clippedText, drawnWithoutEdge, horizontalOverflow, interactive, lineLengths, PRODUCT, settled, statusIconRatios, targetSizes, textSizes } from "./rules";

// The checks every screen's test makes, from the measurements of ./rules.ts.

/** A test that checks colours runs in dark too, which only the tag `@dark` gives it (playwright.config.ts): without it, it fails. */
function runsInDark() {
  if (!test.info().tags.includes("@dark")) throw new Error('This test checks what the theme changes: give it { tag: "@dark" }.');
}

/** axe-core on the page as it stands, or on what `within` names: its violations, and the colour contrasts it could not decide. */
export async function axeDefects(page: Page, within = "html") {
  runsInDark();
  await settled(page);
  const axe = await new AxeBuilder({ page }).include(within).withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"]).analyze();
  return { violations: axe.violations, undecidedContrast: axe.incomplete.filter((r) => r.id === "color-contrast") };
}

/** Every rule a tool can check, on the page as it stands. */
export async function ruleDefects(page: Page): Promise<string[]> {
  runsInDark();
  const defects = [
    ...(await horizontalOverflow(page)),
    ...(await clippedText(page)),
    ...(await targetSizes(page)),
    ...(await textSizes(page)),
    ...(await lineLengths(page)),
  ];
  // shadcn/ui draws some controls of the pages after signing in without an edge, which WCAG 2.2 AA allows of a control
  // that its icon or its words tell (ADR-ARCH-093).
  const edges = (await page.locator(PRODUCT).count()) === 0;
  for (const control of edges ? await interactive(page).all() : []) {
    const name = (await control.textContent())?.trim();
    const atRest = await boundaryRatio(control);
    if (atRest.ratio < 3 && !(await drawnWithoutEdge(control))) defects.push(`boundary at rest below 3:1: ${name} ${atRest.ratio.toFixed(2)} (${atRest.detail})`);
    await control.hover();
    const hovered = await boundaryRatio(control);
    if (hovered.ratio < 3 && !(await drawnWithoutEdge(control))) defects.push(`boundary on hover below 3:1: ${name} ${hovered.ratio.toFixed(2)} (${hovered.detail})`);
    await page.mouse.move(0, 0);
  }
  for (const { ratio, detail } of await statusIconRatios(page)) {
    if (ratio < 3) defects.push(`status icon below 3:1: ${ratio.toFixed(2)} (${detail})`);
  }
  return defects;
}

/** The one button that opens the person's account: in the header, or at the bottom of the product's menu. */
export const accountButton = (page: Page) => page.getByRole("button", { name: "Votre compte", exact: true });

/** The button of the site header that folds the product's menu, or opens it on a phone. The menu's edge has the same name. */
export const menuButton = (page: Page) => page.getByRole("button", { name: "Afficher ou masquer le menu", exact: true }).and(page.locator('[data-slot="sidebar-trigger"]'));

/** The button that shows that the account is asked something: the account's own, or the phone's menu that holds it. */
export const busyButton = (page: Page) => accountButton(page).or(menuButton(page)).filter({ visible: true }).last();

// React keeps a part of the page that has just come hidden for an instant, before it takes its place; the page's
// first read may already be shown by then. What a person has is what is not in such a part.
const IN_PLACE = ":not([hidden] *)";
/** The layout of an account in this state. */
export const state = (page: Page, value: string) => page.locator(`[data-sign-in-state="${value}"]${IN_PLACE}`);
/** What the page says of the service, in the state given or in any that is known. */
export const apiStatus = (page: Page, value?: string) =>
  page.locator((value ? `[data-api-status="${value}"]` : '[data-api-status]:not([data-api-status="pending"])') + IN_PLACE);

/** The address that an entry of the menu has for a company of one of the stub's people (stub-api.mjs). */
export const at = (path: string, person = "one", index = 0) => addressOf(path, companyOf(person, index));

/** Goes to an address without loading the document again, as a link does. */
export const push = (page: Page, path: string) =>
  page.evaluate((to) => (window as unknown as { next: { router: { push: (path: string) => void } } }).next.router.push(to), path);

/** The company's name in the menu: on a phone, once the menu is open. */
export const menuCompany = (page: Page) => page.locator("[data-side-menu] [data-menu-company]");

/** The company's place in the menu a person sees, which opens their companies, and the initials in its square. */
export const companyButton = (page: Page) => page.locator(`[data-side-menu] [data-company-place]${IN_PLACE}`).filter({ visible: true });
export const companyInitials = (page: Page) => page.locator("[data-side-menu] [data-company-place] [data-company-initials]");

/** Opens the product's menu on a phone, where it is closed; gives the menu a person sees. */
export async function openMenu(page: Page) {
  const nav = page.getByRole("navigation", { name: "Menu principal" });
  // One that a choice has just closed is still on its way out.
  await settled(page);
  await expect(async () => {
    if (!(await nav.isVisible())) await menuButton(page).click({ timeout: 500 });
    await expect(nav).toBeVisible({ timeout: 500 });
  }).toPass();
  await settled(page);
  return nav;
}

/** Closes the phone's menu; does nothing where the menu is beside the page. */
export async function closeMenu(page: Page) {
  const sheet = page.getByRole("dialog", { name: "Menu" });
  if (await sheet.count()) await page.keyboard.press("Escape");
  await expect(sheet).toHaveCount(0);
}

/** The company the menu names, as a person finds it: on a phone, by opening the menu, closed again after. `whole`: nothing else is there. */
export async function expectCompany(page: Page, name: string, { whole = false, timeout = 5000 } = {}) {
  await openMenu(page);
  await expect(menuCompany(page)).toBeVisible({ timeout });
  if (whole) await expect(menuCompany(page)).toHaveText(name, { timeout });
  else await expect(menuCompany(page)).toContainText(name, { timeout });
  await closeMenu(page);
}

/** Opens the account's menu, once the page answers. */
export async function openAccount(page: Page) {
  // Not one that is closing.
  const menu = page.locator('[role="menu"][data-open]');
  await expect(async () => {
    if (!(await menu.isVisible())) {
      await expect(busyButton(page)).toBeVisible({ timeout: 500 });
      if (!(await accountButton(page).isVisible())) await openMenu(page);
      await accountButton(page).click({ timeout: 500 });
    }
    await expect(menu).toBeVisible({ timeout: 500 });
  }).toPass();
  await settled(page);
  return menu;
}

/** What the company's place opens, and not one that is closing. */
export const companyPanel = (page: Page) => page.locator("[data-company-panel][data-open]");

/** Opens the panel of the company's place, once the page answers. */
export async function openCompany(page: Page) {
  const menu = companyPanel(page);
  await expect(async () => {
    if (!(await menu.isVisible())) {
      if (!(await companyButton(page).isVisible())) await openMenu(page);
      await companyButton(page).click({ timeout: 500 });
    }
    await expect(menu).toBeVisible({ timeout: 500 });
  }).toPass();
  await settled(page);
  return menu;
}

/** Chooses an action of the account's menu. */
export async function choose(page: Page, action: "Se déconnecter" | "Déconnecter mes autres appareils") {
  await (await openAccount(page)).getByRole("menuitem", { name: action, exact: true }).click();
}

/**
 * Where a name is in the document, the pages Next.js keeps hidden included: every text and attribute, but its own
 * inline data, and the square of the company's place when it holds the initials of one. Run in the page, so it uses nothing
 * from outside: `page.evaluate(namesHeld, names)`.
 */
export function namesHeld(names: string[]): string[] {
  const found: string[] = [];
  for (const square of Array.from(document.querySelectorAll("[data-company-initials]"))) {
    for (const name of names) {
      const words = name.split(" ");
      const initials = `${words[0][0]}${words[words.length - 1][0]}`.toUpperCase();
      if (square.textContent === initials) found.push(`initials: ${initials}`);
    }
  }
  for (const element of Array.from(document.querySelectorAll("*:not(script)"))) {
    const texts = Array.from(element.childNodes)
      .filter((node) => node.nodeType === Node.TEXT_NODE)
      .map((node) => node.textContent ?? "")
      .concat(Array.from(element.attributes).map(({ value }) => value));
    for (const name of names) if (texts.some((text) => text.includes(name))) found.push(`${element.tagName}: ${name}`);
  }
  return found;
}

/** Founds a company by the web application's own routes, after those the account has; gives its identifier. */
export const foundByCall = (page: Page, name: string) =>
  page.evaluate(async (organizationName) => {
    const post = async (path: string, body: object) =>
      (await (await fetch(path, { method: "POST", headers: { "X-CSRF": "1", "Content-Type": "application/json" }, body: JSON.stringify(body) })).json()) as Record<string, never>;
    const { author } = (await (await fetch("/bff/founding/author")).json()) as { author: string };
    let opening = await post("/bff/founding/opening", { author, shown: [] });
    if (opening.organizations) opening = await post("/bff/founding/opening", { author, shown: (opening.organizations as { id: string }[]).map(({ id }) => id) });
    await post("/bff/founding", { author, organizationId: opening.reference, organizationName, workspaceName: organizationName });
    return opening.reference as string;
  }, name);

/** Holds what awaits `opened` until `open` is called. */
export function gate() {
  let open!: () => void;
  const opened = new Promise<void>((resolve) => (open = resolve));
  return { open, opened };
}

/**
 * A still copy of the page, taken the moment `selector` matches: the match and the copy happen in the
 * same task, so the copy is that state, whatever the machine's speed. Its scripts are removed, so
 * nothing changes it afterwards; it is served at the application's own origin, where its stylesheets
 * load as they do for the page, and the checks then take as long as they need. The theme class
 * next-themes set on <html> is in the copy.
 */
export async function frozen(page: Page, selector: string): Promise<Page> {
  const copy = await page.waitForFunction((sel) => {
    if (!document.querySelector(sel)) return null;
    const root = document.documentElement.cloneNode(true) as HTMLElement;
    root.querySelectorAll("script").forEach((s) => s.remove());
    return `<!DOCTYPE html>${root.outerHTML}`;
  }, selector);
  const html = (await copy.jsonValue()) as string;
  const still = await page.context().newPage();
  const url = new URL("/__frozen", page.url()).href;
  await still.route(url, (route) => route.fulfill({ contentType: "text/html; charset=utf-8", body: html }));
  await still.goto(url);
  return still;
}

/** Makes the server's session store fail while `run` runs: its table is away. */
export async function withoutSessions(run: () => Promise<void>) {
  const rename = (from: string, to: string) => {
    const database = new DatabaseSync(process.env.E2E_SESSION_DATABASE_PATH!, { timeout: 5000 });
    try {
      database.exec(`alter table ${from} rename to ${to}`);
    } finally {
      database.close();
    }
  };
  rename("sessions", "sessions_away");
  try {
    await run();
  } finally {
    rename("sessions_away", "sessions");
  }
}

/** A cookie whose session is over. */
export async function withEndedSession(context: BrowserContext) {
  await context.addCookies([{ name: "__Host-Http-session", value: "A".repeat(43), url: "https://127.0.0.1/", secure: true, httpOnly: true, sameSite: "Strict" }]);
}
