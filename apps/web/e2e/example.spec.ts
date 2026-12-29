import { type BrowserContext, expect, type Locator, type Page } from "@playwright/test";

import { entriesOf, isFold, MENU } from "../src/components/menu-entries";
import { COMPANIES, placeIn } from "../src/features/example/companies";
import { sitesSeen } from "../src/features/example/permissions";
import { address, menuOf, type Scope } from "../src/features/example/places";
import { accountButton, axeDefects, choose, closeMenu, companyButton, companyInitials, expectCompany, menuButton, menuCompany, namesHeld, openAccount, openCompany, openMenu, ruleDefects, state, withEndedSession } from "./checks";
import { focusIndicatorRatio, interactive, settled } from "./rules";
import { fromEdge, test } from "./test";

// The example company (issue #580), in the built application: entering and leaving it, choosing a company and a
// site, the menu that follows, and what is refused. The addresses and the permissions one by one are the unit tests'
// (tests/features/example-*.test.ts).
const STUB = "http://127.0.0.1:4010";
const [KOUASSI, LAGUNE, ABIDJAN] = COMPANIES;
const [COCODY, YOPOUGON] = KOUASSI.sites;
const BANNER = "Exemple : ces données sont inventées.";
/** The person's own company on the product, which is none of the example's. */
const OWN = ["Entreprise de test", "Chantier Nord"];
const PHONE = { width: 390, height: 844 };
const DESKTOP = { width: 1280, height: 800 };

const title = (page: Page) => page.getByRole("heading", { level: 1 });
const nav = (page: Page) => page.getByRole("navigation", { name: "Menu principal" });
const banner = (page: Page) => page.getByRole("note").filter({ hasText: BANNER, visible: true });
const leave = (page: Page) => page.getByRole("link", { name: "Quitter l'exemple" }).filter({ visible: true });
const trail = (page: Page) => page.getByRole("navigation", { name: "Où vous êtes" });
const siteButton = (page: Page) => page.locator("[data-side-menu] [data-site-place]");
const siteHeader = (page: Page) => page.locator("[data-site-header]").filter({ visible: true });
const popover = (page: Page) => page.locator('[data-slot="popover-content"][data-open]');
const option = (page: Page, name: string) => popover(page).getByRole("option", { name, exact: true });
const company = (page: Page, name: string) => page.getByRole("menuitemradio", { name });
const held = (page: Page, names = OWN) => page.evaluate(namesHeld, names);

async function setStub(data: { person?: string } = {}) {
  expect((await fetch(`${STUB}/__stub/state`, { method: "POST", body: JSON.stringify(data) })).status).toBe(204);
}
const apiRequests = async (): Promise<number> => (await fetch(`${STUB}/__stub/api-requests`)).json();
test.beforeEach(() => setStub());
test.afterEach(() => setStub());

async function signIn(page: Page, person = "one") {
  await setStub({ person });
  await page.goto("/");
  await page.getByRole("button", { name: "Se connecter" }).click();
  await expect(state(page, "signed-in")).toBeVisible();
  await expect(title(page)).toBeVisible();
  await page.waitForLoadState("networkidle");
}

/** Is at an address of the example: its page, its title and its banner. */
async function isAt(page: Page, scope: Scope, path = "", heading = "Vue d'ensemble") {
  await expect(page).toHaveURL(address(scope, path));
  await expect(title(page)).toHaveText(heading);
  await expect(banner(page)).toHaveCount(1);
}

async function goTo(page: Page, scope: Scope, path = "", heading = "Vue d'ensemble") {
  await page.goto(address(scope, path));
  await isAt(page, scope, path, heading);
  await page.waitForLoadState("networkidle");
}

/** Chooses a company in the menu open: it closes at the press. */
async function chooseCompany(page: Page, name: string) {
  await company(page, name).click();
  await expect(page.getByRole("menu")).toHaveCount(0);
}

/** Opens the choice of a site, from the menu. */
async function openSites(page: Page) {
  await expect(async () => {
    if (!(await popover(page).isVisible())) {
      if (!(await siteButton(page).isVisible())) await openMenu(page);
      await siteButton(page).click({ timeout: 500 });
    }
    await expect(popover(page)).toBeVisible({ timeout: 500 });
  }).toPass();
  await settled(page);
}

/** The words of the menu, « Sécurité » unfolded. */
async function menuWords(page: Page): Promise<string[]> {
  await openMenu(page);
  const fold = nav(page).getByRole("button", { name: "Sécurité", exact: true });
  if ((await fold.getAttribute("aria-expanded")) === "false") await fold.click();
  return nav(page).getByRole("link").allInnerTexts();
}
const expected = (scope: Scope) => menuOf(scope).groups.flatMap(({ items }) => items.flatMap((item) => (isFold(item) ? item.entries : [item]))).map(({ label }) => label);

/** What someone else does in another tab of the same browser. */
async function inAnotherTab(context: BrowserContext, person?: string) {
  const tab = await context.newPage();
  await tab.goto("/");
  await choose(tab, "Se déconnecter");
  await expect(state(tab, "signed-out")).toBeVisible();
  if (person) await signIn(tab, person);
  await tab.close();
}

// What is measured here is colours and what surrounds them: in both themes.
for (const { size, viewport } of [{ size: "phone", viewport: PHONE }, { size: "desktop", viewport: DESKTOP }]) {
  test.describe(size, () => {
    test.use({ viewport });

    for (const { name, scope, path, heading } of [
      { name: "kouassi", scope: { company: KOUASSI }, path: "", heading: "Vue d'ensemble" },
      { name: "lagune", scope: { company: LAGUNE }, path: "", heading: "Vue d'ensemble" },
      { name: "abidjan", scope: { company: ABIDJAN }, path: "", heading: "Vue d'ensemble" },
      { name: "site", scope: { company: KOUASSI, site: YOPOUGON }, path: "/audits-et-inspections", heading: "Audits et inspections" },
      { name: "refused", scope: { company: ABIDJAN }, path: "/rapports", heading: "Page non accessible" },
    ]) {
      test(`the screen ${name} meets the rules, with the menu`, async ({ page }, testInfo) => {
        const shot = (part: string) => page.screenshot({ path: `test-results/screens/${testInfo.project.name}-${size}-example-${name}${part}.png` });
        const whole = async () => {
          expect(await ruleDefects(page)).toEqual([]);
          await page.setViewportSize({ ...viewport, height: 1500 });
          expect(await axeDefects(page)).toEqual({ violations: [], undecidedContrast: [] });
          await page.setViewportSize(viewport);
        };
        await signIn(page);
        await goTo(page, scope, path, heading);
        await shot("");
        // The banner's link covers no part of its sentence, and is in line with it.
        const [link, sentence] = await banner(page).evaluate((element) => {
          const range = document.createRange();
          range.selectNodeContents(element.querySelector('[data-slot="alert-title"]')!);
          const text = document.createRange();
          text.selectNodeContents(element.querySelector("a")!);
          return [text, range].map((one) => one.getBoundingClientRect()).map(({ left, right, top, bottom }) => ({ left, right, top, bottom }));
        });
        expect(link.top, JSON.stringify({ link, sentence })).toBeGreaterThanOrEqual(sentence.bottom);
        expect(Math.abs(link.left - sentence.left), JSON.stringify({ link, sentence })).toBeLessThan(1);
        await whole();
        if (size === "phone") {
          await openMenu(page);
          await shot("-menu");
          await whole();
        }
      });
    }

    test("the two choices meet the rules, and show the focus of the keyboard", async ({ page }, testInfo) => {
      const shot = (part: string) => page.screenshot({ path: `test-results/screens/${testInfo.project.name}-${size}-example-choice-${part}.png` });
      await signIn(page);
      await goTo(page, { company: KOUASSI, site: COCODY });

      const menu = await openCompany(page);
      await page.keyboard.press("Home");
      for (const one of await menu.getByRole("menuitemradio").all()) {
        await expect(one).toBeFocused();
        const { ratio, detail } = await focusIndicatorRatio(one);
        expect(ratio, detail).toBeGreaterThanOrEqual(3);
        await page.keyboard.press("ArrowDown");
      }
      await shot("company");
      expect(await ruleDefects(page)).toEqual([]);
      expect(await axeDefects(page, '[role="menu"]')).toEqual({ violations: [], undecidedContrast: [] });
      await page.keyboard.press("Escape");
      await expect(menu).toHaveCount(0);

      await openSites(page);
      const field = popover(page).getByRole("combobox");
      await field.focus();
      // Drawn around the whole search field, its icon included, and nowhere inside; only while it has the focus.
      const search = popover(page).locator('[data-slot="input-group"]').filter({ has: page.locator("svg") }).filter({ has: page.getByRole("combobox") });
      const ring = await focusIndicatorRatio(search);
      expect(ring.ratio, ring.detail).toBeGreaterThanOrEqual(3);
      expect((await focusIndicatorRatio(field)).ratio).toBe(0);
      await popover(page).getByRole("button", { name: "Fermer" }).focus();
      expect((await focusIndicatorRatio(search)).ratio).toBe(0);
      await field.focus();
      for (const name of ["Tous les chantiers", ...KOUASSI.sites.map((site) => site.name)]) {
        await expect(option(page, name)).toHaveAttribute("aria-selected", "true");
        // The present site stays the one told, whichever option the keyboard is on.
        await expect(popover(page).locator('[aria-current="true"]')).toHaveText([COCODY.name]);
        const { ratio, detail } = await focusIndicatorRatio(option(page, name));
        expect(ratio, detail).toBeGreaterThanOrEqual(3);
        await page.keyboard.press("ArrowDown");
      }
      await shot("site");
      // The popover's controls alone are measured: the field, the options and the button that closes it.
      expect(await interactive(page).count()).toBe(1 + 1 + KOUASSI.sites.length + 1);
      expect(await ruleDefects(page)).toEqual([]);
      expect(await axeDefects(page, '[data-slot="popover-content"]')).toEqual({ violations: [], undecidedContrast: [] });
    });
  });
}

test.describe("on a computer, the menu folded to its icons", () => {
  test.use({ viewport: DESKTOP });
  test("both places keep their icon, say their name and open their choice", async ({ page }, testInfo) => {
    await signIn(page);
    await goTo(page, { company: KOUASSI, site: COCODY });
    await menuButton(page).click();
    await expect(page.locator('[data-slot="sidebar"][data-collapsible="icon"]')).toHaveCount(1);
    await settled(page);
    const tooltip = page.locator('[data-slot="tooltip-content"][data-open]');
    await expect(companyButton(page).getByText("KB", { exact: true })).toBeInViewport({ ratio: 1 });
    await expect(siteButton(page).locator("svg").first()).toBeInViewport({ ratio: 1 });
    await companyButton(page).hover();
    await expect(tooltip).toHaveText(["Kouassi BTP"]);
    await siteButton(page).hover();
    await expect(tooltip).toHaveText(["Résidence Cocody"]);
    await page.mouse.move(700, 500);
    await expect(tooltip).toHaveCount(0);
    await page.screenshot({ path: `test-results/screens/${testInfo.project.name}-desktop-example-folded.png` });
    expect(await ruleDefects(page)).toEqual([]);
    expect(await axeDefects(page)).toEqual({ violations: [], undecidedContrast: [] });
    await openSites(page);
    await option(page, "Immeuble Yopougon").click();
    await isAt(page, { company: KOUASSI, site: YOPOUGON });
    await openCompany(page);
    await chooseCompany(page, "Lagune Construction");
    await isAt(page, { company: LAGUNE });
  });
});

// The journeys: the theme changes nothing of them.
test.describe("journeys", () => {
  test.skip(({ colorScheme }) => colorScheme === "dark", "the theme changes nothing of a journey");

  test("a person enters the example from « Vue d'ensemble » and from the company's place, and leaves it", async ({ page }) => {
    await signIn(page);
    await page.getByRole("main").getByRole("link", { name: MENU.example.label }).click();
    await isAt(page, { company: KOUASSI });
    await leave(page).click();
    await expect(page).toHaveURL("/");
    await expect(page.getByText("Aucun chantier pour le moment.").filter({ visible: true })).toHaveCount(1);
    await expect(banner(page)).toHaveCount(0);
    await expectCompany(page, OWN[0]);
    await (await openCompany(page)).getByRole("menuitem", { name: MENU.example.label }).click();
    await isAt(page, { company: KOUASSI });
    await expect(page.getByRole("dialog")).toHaveCount(0);
  });

  for (const [size, viewport] of [["phone", PHONE], ["desktop", DESKTOP]] as const) {
    test(`each company and each site is chosen by a press: ${size}`, async ({ page }) => {
      test.setTimeout(60_000);
      await page.setViewportSize(viewport);
      await signIn(page);
      await goTo(page, { company: LAGUNE });
      for (const one of COMPANIES) {
        const menu = await openCompany(page);
        await expect(menu.getByRole("group", { name: "Mon entreprise" }).getByRole("menuitemradio")).toHaveText([/^Kouassi BTP/]);
        await expect(menu.getByRole("group", { name: "J'interviens chez" }).getByRole("menuitemradio")).toHaveText([/^Lagune Construction/, /^Abidjan Travaux/]);
        for (const { name, ...rest } of COMPANIES) await expect(company(page, name)).toContainText(placeIn({ name, ...rest }));
        await chooseCompany(page, one.name);
        await isAt(page, { company: one });
        await openMenu(page);
        await expect(companyButton(page)).toContainText(one.name);
        const all = one === ABIDJAN ? "Tous mes chantiers" : "Tous les chantiers";
        await expect(siteButton(page)).toHaveText(all);
        for (const site of sitesSeen(one)) {
          await openSites(page);
          await expect(popover(page).getByRole("option")).toHaveText([all, ...sitesSeen(one).map(({ name }) => name)]);
          await option(page, site.name).click();
          await isAt(page, { company: one, site });
          await openMenu(page);
          await expect(siteButton(page)).toHaveText(site.name);
        }
        await openSites(page);
        await expect(popover(page).locator('[data-checked="true"]')).toHaveText([sitesSeen(one).at(-1)!.name]);
        await option(page, all).click();
        await isAt(page, { company: one });
        const reopened = await openCompany(page);
        await expect(reopened.getByRole("menuitemradio", { checked: true })).toHaveText([new RegExp(`^${one.name}`)]);
        await page.keyboard.press("Escape");
        await expect(reopened).toHaveCount(0);
        await closeMenu(page);
      }
    });
  }

  test("a finger enters, chooses each company, and each site from the phone's header or from the menu, and leaves", async ({ browser, baseURL }) => {
    test.setTimeout(60_000);
    const context = await browser.newContext({ baseURL, viewport: PHONE, hasTouch: true, isMobile: true, locale: "fr-FR", extraHTTPHeaders: fromEdge(test.info().testId) });
    try {
      const page = await context.newPage();
      await signIn(page);
      await page.getByRole("main").getByRole("link", { name: MENU.example.label }).tap();
      await isAt(page, { company: KOUASSI });
      for (const one of [LAGUNE, ABIDJAN, KOUASSI]) {
        await openMenu(page);
        await companyButton(page).tap();
        await company(page, one.name).tap();
        await isAt(page, { company: one });
        await expect(page.getByRole("menu").or(page.getByRole("dialog"))).toHaveCount(0);
        await expect(siteHeader(page)).toHaveText(`${one === ABIDJAN ? "Tous mes chantiers" : "Tous les chantiers"}, ${one.name}`);
        for (const [index, site] of sitesSeen(one).entries()) {
          // The two places that open the choice, one after the other.
          if (index % 2) {
            await openMenu(page);
            await siteButton(page).tap();
          } else await siteHeader(page).tap();
          await option(page, site.name).tap();
          await isAt(page, { company: one, site });
          await expect(popover(page).or(page.getByRole("dialog"))).toHaveCount(0);
          await expect(siteHeader(page)).toHaveText(`${site.name}, ${one.name}`);
        }
      }
      await leave(page).tap();
      await expect(page).toHaveURL("/");
    } finally {
      await context.close();
    }
  });

  test("the keyboard alone enters, chooses each company and each site, and leaves", async ({ page }) => {
    test.setTimeout(60_000);
    await page.setViewportSize(DESKTOP);
    await signIn(page);
    /** Reaches a control as a person does, from wherever the focus is, and presses it. */
    const reach = async (control: Locator) => {
      for (let presses = 0; presses < 60 && !(await control.evaluate((element) => element === document.activeElement)); presses++) await page.keyboard.press("Tab");
      await expect(control).toBeFocused();
      await page.keyboard.press("Enter");
    };
    await reach(page.getByRole("main").getByRole("link", { name: MENU.example.label }));
    await isAt(page, { company: KOUASSI });
    await page.waitForLoadState("networkidle");
    for (const one of [LAGUNE, ABIDJAN, KOUASSI]) {
      await reach(companyButton(page));
      await expect(company(page, one.name)).toBeVisible();
      await page.keyboard.press("Home");
      for (let presses = 0; presses < COMPANIES.indexOf(one); presses++) await page.keyboard.press("ArrowDown");
      await expect(company(page, one.name)).toBeFocused();
      await page.keyboard.press("Enter");
      await isAt(page, { company: one });
      await expect(page.getByRole("menu")).toHaveCount(0);
      for (const [index, site] of sitesSeen(one).entries()) {
        await reach(siteButton(page));
        await expect(popover(page).getByRole("combobox")).toBeFocused();
        await page.keyboard.press("Home");
        for (let presses = 0; presses <= index; presses++) await page.keyboard.press("ArrowDown");
        await expect(option(page, site.name)).toHaveAttribute("aria-selected", "true");
        await page.keyboard.press("Enter");
        await isAt(page, { company: one, site });
        await expect(popover(page)).toHaveCount(0);
      }
    }
    await reach(leave(page));
    await expect(page).toHaveURL("/");
  });

  test("the choice of a site finds a name without its accent, and keeps the focus until it is closed", async ({ page }) => {
    await page.setViewportSize(DESKTOP);
    await signIn(page);
    await goTo(page, { company: ABIDJAN });
    const open = async () => {
      await siteButton(page).focus();
      await page.keyboard.press("Enter");
      await expect(popover(page).getByRole("combobox")).toBeFocused();
    };
    await open();
    await page.keyboard.type("ecole");
    await expect(popover(page).getByRole("option")).toHaveText(["École de Treichville"]);
    await page.keyboard.press("Enter");
    await isAt(page, { company: ABIDJAN, site: ABIDJAN.sites[1] });
    await open();
    await page.keyboard.type("plateau");
    await expect(popover(page)).toContainText("Aucun chantier à ce nom.");
    // Its button closes it for a finger with a screen reader.
    const close = popover(page).getByRole("button", { name: "Fermer" });
    for (const one of [close, popover(page).getByRole("combobox"), close]) {
      await page.keyboard.press("Tab");
      await expect(one).toBeFocused();
    }
    await page.keyboard.press("Enter");
    await expect(popover(page)).toHaveCount(0);
    await expect(siteButton(page)).toBeFocused();
    await open();
    await page.keyboard.press("Escape");
    await expect(popover(page)).toHaveCount(0);
    await expect(siteButton(page)).toBeFocused();
  });

  test("choosing another site stays on « Constats », and a link, a reload and going back lead to the same place", async ({ page }) => {
    await page.setViewportSize(DESKTOP);
    await signIn(page);
    const present = nav(page).getByRole("link", { name: "Constats", exact: true });
    const onSite = async (site: typeof COCODY) => {
      await isAt(page, { company: KOUASSI, site }, "/constats", "Constats");
      await expect(page).toHaveTitle("Constats - Rocelis");
      await expect(siteButton(page)).toHaveText(site.name);
      await expect(present).toHaveAttribute("aria-current", "page");
      await expect(trail(page).getByRole("listitem").filter({ hasText: /./ })).toHaveText(["Kouassi BTP", site.name, "Constats"]);
    };
    await goTo(page, { company: KOUASSI, site: COCODY }, "/constats", "Constats");
    await onSite(COCODY);
    await openSites(page);
    await option(page, "Immeuble Yopougon").click();
    await onSite(YOPOUGON);
    await page.reload();
    await onSite(YOPOUGON);
    await page.goBack();
    await onSite(COCODY);
    await page.goForward();
    await onSite(YOPOUGON);
    // The first two steps are links.
    await trail(page).getByRole("link", { name: "Immeuble Yopougon" }).click();
    await isAt(page, { company: KOUASSI, site: YOPOUGON });
    await trail(page).getByRole("link", { name: "Kouassi BTP" }).click();
    await isAt(page, { company: KOUASSI });
  });

  test("the menu holds exactly what the person may use, in each company and on a site", async ({ page }) => {
    await page.setViewportSize(DESKTOP);
    await signIn(page);
    for (const one of COMPANIES) for (const site of [undefined, sitesSeen(one)[0]]) {
      await goTo(page, { company: one, site });
      expect(await menuWords(page)).toEqual(expected({ company: one, site }));
      await expect(nav(page).getByRole("group", { name: "Pilotage" })).toHaveCount(one === ABIDJAN ? 0 : 1);
      await expect(nav(page).getByRole("group", { name: "Organisation" })).toHaveCount(one === ABIDJAN || site ? 0 : 1);
      await expect(nav(page).getByRole("group", { name: "Ce chantier" })).toHaveCount(site ? 1 : 0);
    }
  });

  for (const [where, scope] of [["all the sites", { company: KOUASSI }], ["one site", { company: KOUASSI, site: COCODY }]] as const) {
    test(`every page of the menu opens, says what it is for, and shows the banner: ${where}`, async ({ page }) => {
      test.setTimeout(90_000);
      await page.setViewportSize(DESKTOP);
      await signIn(page);
      await goTo(page, scope);
      await menuWords(page);
      const { groups, account } = menuOf(scope);
      for (const entry of entriesOf({ ...MENU, groups, account, company: [] })) {
        if (account.includes(entry)) await (await openAccount(page)).getByRole("menuitem", { name: entry.label, exact: true }).click();
        else await nav(page).getByRole("link", { name: entry.label, exact: true }).click();
        await expect(page).toHaveURL(entry.path);
        await expect(title(page)).toHaveText(entry.label);
        await expect(banner(page)).toHaveCount(1);
        await expect(leave(page)).toHaveCount(1);
        for (const text of ["En préparation", entry.sentence!, ...entry.lines!]) {
          await expect(page.getByRole("main").getByText(text, { exact: true }).filter({ visible: true })).toHaveCount(1);
        }
      }
    });
  }

  test("a site and a page that are not theirs show neither their content nor their name", async ({ page }) => {
    await page.setViewportSize(DESKTOP);
    await signIn(page);
    for (const [path, said, names] of [
      ["/chantiers/tour-plateau", "Vous n'avez pas accès à ce chantier.", ["Plateau"]],
      ["/chantiers/tour-plateau/constats", "Vous n'avez pas accès à ce chantier.", ["Plateau", "Les dangers, les incidents"]],
      ["/rapports", "Cette page n'est pas pour vous.", ["Rapports", "Les rapports à partager"]],
      ["/chantiers/residence-marcory/reglages-du-chantier", "Cette page n'est pas pour vous.", ["Réglages"]],
    ] as const) {
      await page.goto(`/exemple/abidjan-travaux${path}`);
      await expect(title(page)).toHaveText("Page non accessible");
      await expect(page).toHaveTitle("Page non accessible - Rocelis");
      await expect(page.getByText(said).filter({ visible: true })).toHaveCount(1);
      await expect(banner(page)).toHaveCount(1);
      await page.waitForLoadState("networkidle");
      expect(await held(page, [...names]), path).toEqual([]);
      await openSites(page);
      await expect(popover(page).getByRole("option")).toHaveText(["Tous mes chantiers", "Résidence Marcory", "École de Treichville"]);
      await option(page, "Résidence Marcory").click();
      await isAt(page, { company: ABIDJAN, site: ABIDJAN.sites[0] });
    }
    await page.goto("/exemple/autre/constats");
    await expect(title(page)).toHaveText("Page introuvable");
    await expect(banner(page)).toHaveCount(1);
  });

  for (const person of ["one", "several"]) {
    test(`the person's own company is nowhere in the example, and no choice asks the API anything: ${person}`, async ({ page }) => {
      await page.setViewportSize(DESKTOP);
      await signIn(page, person);
      if (person === "one") {
        await expect(menuCompany(page)).toContainText(OWN[0]);
        await expect(companyInitials(page)).toHaveText("ET");
      } else await expect(page.getByRole("main").getByText(OWN[0], { exact: true })).toBeVisible();
      expect(await held(page)).not.toEqual([]);

      await page.getByRole("main").getByRole("link", { name: MENU.example.label }).click();
      await isAt(page, { company: KOUASSI });
      // Nothing to see from the first instant; React takes it out of the layout that Next.js keeps hidden just after.
      for (const name of OWN) expect(await page.locator("body").innerText()).not.toContain(name);
      await expect.poll(() => held(page), { timeout: 1000 }).toEqual([]);
      await page.waitForLoadState("networkidle");
      expect(await held(page)).toEqual([]);

      const before = await apiRequests();
      expect(before).toBeGreaterThan(0);
      await openCompany(page);
      await chooseCompany(page, "Lagune Construction");
      await isAt(page, { company: LAGUNE });
      await openSites(page);
      await option(page, "Centre Koumassi").click();
      await isAt(page, { company: LAGUNE, site: LAGUNE.sites[1] });
      await page.waitForLoadState("networkidle");
      expect(await held(page)).toEqual([]);
      // Nor does a link opened in the browser, nor a return to the tab, which reads the example's page again.
      const errors: string[] = [];
      page.on("pageerror", (error) => errors.push(error.message));
      await goTo(page, { company: KOUASSI, site: COCODY }, "/constats", "Constats");
      const read = page.waitForResponse((response) => response.request().headers()["x-page-read"] !== undefined);
      await page.evaluate(() => window.dispatchEvent(new Event("focus")));
      expect((await read).ok()).toBe(true);
      await page.waitForLoadState("networkidle");
      await isAt(page, { company: KOUASSI, site: COCODY }, "/constats", "Constats");
      expect(errors).toEqual([]);
      expect(await held(page)).toEqual([]);
      expect(await apiRequests()).toBe(before);
    });
  }

  test("leaving the example after another person has signed in never shows the former one's company", async ({ page, context }) => {
    await page.setViewportSize(DESKTOP);
    await signIn(page);
    await expectCompany(page, OWN[0]);
    await page.getByRole("main").getByRole("link", { name: MENU.example.label }).click();
    await isAt(page, { company: KOUASSI });
    await page.waitForLoadState("networkidle");
    await inAnotherTab(context, "port");
    // At each image drawn from the press on.
    await page.evaluate(
      ([names, find]) => {
        const holds = new Function(`return (${find})`)() as (names: string[]) => string[];
        const seen: string[] = ((window as unknown as { __seen: string[] }).__seen = []);
        const look = () => {
          seen.push(...holds(names as string[]));
          requestAnimationFrame(look);
        };
        look();
      },
      [OWN, namesHeld.toString()] as const,
    );
    await leave(page).click();
    await expect(page).toHaveURL("/");
    await expect(menuCompany(page)).toHaveText("Société du Port");
    expect(await page.evaluate(() => (window as unknown as { __seen: string[] }).__seen)).toEqual([]);
  });

  test("whoever is not signed in is shown nothing of the example", async ({ page, context }) => {
    await page.setViewportSize(DESKTOP);
    const nothing = async (heading: string) => {
      await expect(title(page)).toHaveText(heading);
      await expect(page).toHaveTitle("Rocelis");
      await expect(page.getByRole("note").or(nav(page))).toHaveCount(0);
      expect(await held(page, ["Kouassi", "Cocody", "Les dangers", "Exemple"])).toEqual([]);
    };
    const deep = address({ company: KOUASSI, site: COCODY }, "/constats");
    const sent = await (await context.request.get(deep)).text();
    for (const word of ["Résidence Cocody", "Constats - Rocelis", "Les dangers, les incidents", BANNER]) expect(sent).not.toContain(word);
    await page.goto(deep);
    await nothing("Bienvenue");

    // A return to the tab once signed out from another one.
    await signIn(page);
    await goTo(page, { company: KOUASSI, site: COCODY }, "/constats", "Constats");
    await inAnotherTab(context);
    await page.evaluate(() => window.dispatchEvent(new Event("focus")));
    await nothing("Bienvenue");

    // A session that ends, then a navigation inside the example.
    await signIn(page);
    await goTo(page, { company: KOUASSI });
    await withEndedSession(context);
    await nav(page).getByRole("link", { name: "Documents", exact: true }).click();
    await nothing("Connexion");
    await expect(accountButton(page)).toHaveCount(0);
  });
});
