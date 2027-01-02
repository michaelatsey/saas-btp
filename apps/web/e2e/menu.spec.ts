import { type Browser, expect, type Page } from "@playwright/test";

import { entriesOf, entryAt, MENU, type MenuEntry, needsCompany, shownMenu } from "../src/components/menu-entries";
import { COMPANY } from "../src/lib/company-address";
import { accountButton, at, axeDefects, choose, closeMenu, companyButton, companyInitials, companyPanel, frozen, gate, menuButton, menuCompany, namesHeld, openAccount, openCompany, openMenu, ruleDefects, state, withEndedSession, withoutSessions } from "./checks";
import { focusIndicatorRatio, itemFocusDefects, settled, targetSizes } from "./rules";
import { fromEdge, test } from "./test";

// The product's layout and its menu (issue #574), in the built application. What each person sees on the first
// page is company.spec.ts's; a tab returned to is tab-return.spec.ts's.
const WEB = "http://127.0.0.1:3100";
const STUB = "http://127.0.0.1:4010";
const NAMES = ["Entreprise de test", "Chantier Nord"];
const VIEWPORTS = [
  { size: "phone", viewport: { width: 390, height: 844 } },
  { size: "desktop", viewport: { width: 1280, height: 800 } },
];
const DESKTOP = VIEWPORTS[1].viewport;

const HOME = "Vue d'ensemble";
const [CONSTATS, SITES, DOCUMENTS] = [`${COMPANY}/safety/constats`, `${COMPANY}/sites`, `${COMPANY}/documents`];
const COMPANIES = "/account/companies";
/** What is there for everybody, whatever their companies. */
const OWN_WORK = ["Boîte de réception", "Mes tâches"];
const NOT_READ = "Vos informations n'ont pas pu être lues";
const title = (page: Page) => page.getByRole("heading", { level: 1 });
/** What a page says under the title that its header has. */
const notRead = (page: Page) => page.getByRole("heading", { level: 2, name: NOT_READ, exact: true });
/** The page under its site header. */
const content = (page: Page) => page.locator("main [data-columns]");
const nav = (page: Page) => page.getByRole("navigation", { name: "Menu principal" });
const fold = (page: Page) => nav(page).getByRole("button", { name: "Sécurité" });
const link = (page: Page, name: string) => nav(page).getByRole("link", { name, exact: true });
const tooltip = (page: Page) => page.locator('[data-slot="tooltip-content"][data-open]');
const held = (page: Page, names = NAMES) => page.evaluate(namesHeld, names);

async function setStub(data: { person?: string; delayMs?: number; available?: boolean } = {}) {
  expect((await fetch(`${STUB}/__stub/state`, { method: "POST", body: JSON.stringify(data) })).status).toBe(204);
}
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

/** Opens an entry as a person does: from the menu, unfolded if need be, or from the account's or the company's. */
async function press(page: Page, { path, label }: Pick<MenuEntry, "path" | "label">) {
  if (MENU.account.some((entry) => entry.path === path)) {
    await (await openAccount(page)).getByRole("menuitem", { name: label, exact: true }).click();
  } else if (MENU.company.some((entry) => entry.path === path)) {
    await (await openCompany(page)).getByRole("menuitem", { name: label, exact: true }).click();
  } else {
    await openMenu(page);
    if (!(await link(page, label).isVisible())) await fold(page).click();
    await link(page, label).click();
  }
}
const entry = (path: string) => entryAt(path)!;

async function meetsTheRules(page: Page) {
  expect(await ruleDefects(page)).toEqual([]);
  // As high as the whole menu: axe cannot decide the contrast of an entry that the edge of the list cuts.
  const { width, height } = page.viewportSize()!;
  await page.setViewportSize({ width, height: 1500 });
  expect(await axeDefects(page)).toEqual({ violations: [], undecidedContrast: [] });
  await page.setViewportSize({ width, height });
}

/**
 * The texts of the side menu that a person can see, whole or in part, but the company's initials, which are drawn as an icon is.
 * A box of one pixel holds words for a screen reader alone.
 */
const seenInMenu = (page: Page) =>
  nav(page).evaluate((menu) =>
    Array.from(menu.querySelectorAll<HTMLElement>("*:not([data-company-initials])"))
      .filter((el) => Array.from(el.childNodes).some((node) => node.nodeType === Node.TEXT_NODE && node.textContent?.trim()) && el.checkVisibility({ visibilityProperty: true, opacityProperty: true }))
      .filter((el) => {
        const { left, right, width, height } = el.getBoundingClientRect();
        if (width <= 1 && height <= 1) return false;
        let clip = el.parentElement;
        while (clip && clip !== menu && getComputedStyle(clip).overflowX === "visible") clip = clip.parentElement;
        const box = clip!.getBoundingClientRect();
        return Math.min(right, box.right) - Math.max(left, box.left) > 0.5;
      })
      .map((el) => el.textContent!.trim()),
  );

for (const { size, viewport } of VIEWPORTS) {
  test.describe(size, () => {
    test.use({ viewport });
    const shot = (page: Page, theme: string, name: string) => page.screenshot({ path: `test-results/screens/${theme}-${size}-menu-${name}.png` });

    for (const { name, person, path, unfolded } of [
      { name: "several", person: "several", path: "/", unfolded: false },
      { name: "not-ready", person: "one", path: at(CONSTATS), unfolded: true },
      { name: "overview", person: "one", path: at(COMPANY), unfolded: false },
      { name: "overview-of-several", person: "several", path: at(COMPANY, "several"), unfolded: false },
      { name: "settings", person: "one", path: at(`${COMPANY}/settings/information`), unfolded: false },
      { name: "companies", person: "several", path: COMPANIES, unfolded: false },
      { name: "long-name", person: "long-name", path: at(COMPANY, "long-name"), unfolded: false },
      // Whole there, where the menu ends them by an ellipsis.
      { name: "long-name-whole", person: "long-name", path: COMPANIES, unfolded: false },
    ]) {
      test(`the screen ${name} meets the rules, the menu closed and open`, { tag: "@dark" }, async ({ page }, testInfo) => {
        await signIn(page, person);
        await page.goto(path);
        await expect(title(page)).toHaveText(entry(path).label);
        await page.waitForLoadState("networkidle");
        await shot(page, testInfo.project.name, name);
        if (size === "phone") {
          await meetsTheRules(page);
          await openMenu(page);
          await shot(page, testInfo.project.name, `${name}-open`);
        }
        // With several companies, no entry leads to one of them from a page that is not a company's.
        const led = person !== "several" || path.startsWith("/companies/");
        if (led) await expect(fold(page)).toHaveAttribute("aria-expanded", String(unfolded));
        else await expect(fold(page)).toHaveCount(0);
        // The account stays in view, whatever the length of the company's name.
        await expect(accountButton(page)).toBeInViewport({ ratio: 1 });
        await expect(link(page, led ? HOME : OWN_WORK[0])).toBeInViewport({ ratio: 1 });
        await meetsTheRules(page);
      });
    }

    test("while the companies are read, and when they cannot be, the menu is there without a name", { tag: "@dark" }, async ({ page }, testInfo) => {
      await signIn(page);
      await setStub({ delayMs: 4000 });
      const reading = 'main[data-sign-in-state="signed-in"] [data-columns] .animate-spin:not([hidden] *)';
      for (const open of size === "phone" ? [false, true] : [false]) {
        await page.goto("/", { waitUntil: "commit" });
        await expect(state(page, "signed-in")).toContainText("Lecture en cours");
        if (open) await openMenu(page);
        // Still, so that the checks take the time they need.
        const still = await frozen(page, reading);
        await expect(still.locator(reading)).toBeVisible();
        if (open || size === "desktop") {
          // The places of what leads to a company, which nobody knows yet; the rest is there.
          for (const label of OWN_WORK) await expect(link(still, label)).toBeVisible();
          await expect(nav(still).locator("[data-entry-place]")).toHaveCount(shownMenu().groups.flatMap(({ items }) => items.filter(needsCompany)).length);
          await expect(nav(still).getByRole("link")).toHaveCount(OWN_WORK.length);
        }
        await expect(still.locator("[data-menu-company], [data-company-initials]")).toHaveCount(0);
        if (open || size === "desktop") await expect(companyButton(still)).toHaveText("Mes entreprises");
        await shot(still, testInfo.project.name, open ? "reading-open" : "reading");
        await meetsTheRules(still);
        await still.close();
      }

      await setStub({ available: false });
      await page.goto("/");
      await expect(notRead(page)).toBeVisible();
      await expect(title(page)).toHaveText("Accueil");
      await openMenu(page);
      await expect(nav(page).getByRole("link")).toHaveText(OWN_WORK);
      await expect(nav(page).locator("[data-entry-place]")).toHaveCount(0);
      await expect(page.locator("[data-menu-company], [data-company-initials]")).toHaveCount(0);
      await expect(companyButton(page)).toHaveText("Mes entreprises");
      await shot(page, testInfo.project.name, "unreadable");
      if (size === "desktop") {
        // The service's state is at the top of the content, under the site header and above what the page says.
        const service = (await page.getByRole("banner").locator("[data-status-message]").filter({ visible: true }).boundingBox())!;
        const says = (await notRead(page).boundingBox())!;
        expect([service.x, service.y]).toEqual([312, 80]);
        expect(says.x).toBe(service.x);
        expect(says.y).toBeGreaterThanOrEqual(service.y + service.height);
      }
      await meetsTheRules(page);
    });

    test("every entry of the list opens its page, which names itself and says whether it is ready", async ({ page }) => {
      test.setTimeout(90_000);
      await signIn(page);
      const menu = shownMenu();
      for (const one of entriesOf({ ...menu, settings: [] })) {
        await press(page, one);
        await expect(page).toHaveURL(at(one.path));
        await expect(title(page)).toHaveText(one.label);
        await expect(page).toHaveTitle(`${one.label} - Rocelis`);
        const main = page.getByRole("main");
        await expect(main.getByText("En préparation", { exact: true }).filter({ visible: true })).toHaveCount(one.state === "coming" ? 1 : 0);
        for (const line of [...(one.path === COMPANY ? [] : [one.sentence!]), ...(one.lines ?? [])]) {
          await expect(main.getByText(line, { exact: true }).filter({ visible: true })).toHaveCount(1);
        }
        // Nothing there to press that would do nothing.
        await expect(content(page).getByRole("button").or(content(page).getByRole("link"))).toHaveText(one.path === COMPANIES ? [NAMES.join(""), "Créer une autre entreprise"] : []);
        // The first thing to do is on the overview only, and leads to an entry's page.
        await expect(main.getByRole("banner").getByRole("link")).toHaveText(one.path === COMPANY ? [menu.create.label] : []);
        expect(await page.locator("body").innerText()).not.toMatch(/espace/i);
        const current = page.locator('[data-side-menu] [aria-current="page"]');
        const opener = menu.account.includes(one) ? openAccount : menu.company.includes(one) ? openCompany : undefined;
        await openMenu(page);
        await expect(current).toHaveText(opener ? [] : [one.label]);
        if (opener) {
          await expect((await opener(page)).locator('[aria-current="page"]')).toHaveText([one.label]);
          await page.keyboard.press("Escape");
          await expect(page.getByRole("menu")).toHaveCount(0);
        }
        await closeMenu(page);
      }
      await press(page, entry(COMPANY));
      await page.getByRole("banner").getByRole("link", { name: menu.create.label }).click();
      await expect(page).toHaveURL(at(menu.create.path));
      await expect(title(page)).toHaveText("Chantiers");
    });

    test("the company's place opens « Mes entreprises » by the keyboard, and its menu meets the rules", { tag: "@dark" }, async ({ page }, testInfo) => {
      await signIn(page);
      await openMenu(page);
      await expect(companyInitials(page)).toHaveText("ET");
      await expect(nav(page).getByRole("button", { name: "Entreprise Entreprise de test Chantier Nord", exact: true })).toHaveCount(1);
      // The product's line, then the company's, each alone on its own.
      const [product, company] = await Promise.all([nav(page).getByText("Rocelis", { exact: true }).boundingBox(), companyButton(page).boundingBox()]);
      expect(company!.y).toBeGreaterThanOrEqual(product!.y + product!.height);
      await companyButton(page).focus();
      await page.keyboard.press("Tab");
      await page.keyboard.press("Shift+Tab");
      await expect(companyButton(page)).toBeFocused();
      const place = await focusIndicatorRatio(companyButton(page));
      expect(place.ratio, place.detail).toBeGreaterThanOrEqual(3);
      await page.keyboard.press("Enter");
      const menu = companyPanel(page);
      await expect(menu).toBeVisible();
      await expect(menu.getByRole("menuitem")).toHaveText([/Entreprise de test/, "Mes entreprises", "Créer une autre entreprise"]);
      await page.keyboard.press("Home");
      await page.keyboard.press("ArrowDown");
      const item = menu.getByRole("menuitem", { name: "Mes entreprises" });
      await expect(item).toBeFocused();
      await settled(page);
      await shot(page, testInfo.project.name, "company-place");
      await page.keyboard.press("Home");
      for (const one of await menu.getByRole("menuitem").all()) {
        await expect(one).toBeFocused();
        const { ratio, detail } = await focusIndicatorRatio(one);
        expect(ratio, detail).toBeGreaterThanOrEqual(3);
        expect(await itemFocusDefects(one)).toEqual([]);
        await page.keyboard.press("ArrowDown");
      }
      expect(await ruleDefects(page)).toEqual([]);
      expect(await axeDefects(page, "[data-company-panel]")).toEqual({ violations: [], undecidedContrast: [] });
      await page.keyboard.press("Escape");
      await expect(menu).toHaveCount(0);
      await expect(companyButton(page)).toBeFocused();
      await page.keyboard.press("Enter");
      await expect(item).toBeVisible();
      await page.keyboard.press("Home");
      await page.keyboard.press("ArrowDown");
      await expect(item).toBeFocused();
      await page.keyboard.press("Enter");
      await expect(title(page)).toHaveText("Mes entreprises");
      await expect(page.getByRole("dialog")).toHaveCount(0);
    });

    test("a page of the menu opened by its address is that of the person who opens it", async ({ page }) => {
      const opened = async (heading: string, menu: boolean, person = "one") => {
        await page.goto(at(CONSTATS, person));
        await expect(title(page)).toHaveText(heading);
        await expect(menuButton(page)).toHaveCount(menu ? 1 : 0);
        await expect(nav(page)).toHaveCount(menu && size === "desktop" ? 1 : 0);
      };
      await opened("Bienvenue", false);
      expect(await held(page)).toEqual([]);
      await signIn(page);
      await opened("Constats", true);
      await setStub({ available: false });
      await opened("Constats", true);
      await expect(notRead(page)).toBeVisible();
      await choose(page, "Se déconnecter");
      await expect(state(page, "signed-out")).toBeVisible();
      await signIn(page, "none");
      // Said at no company's address: that one is hidden from them.
      await opened("Cette page n'existe pas, ou vous n'y avez pas accès", false);
      await choose(page, "Se déconnecter");
      await expect(state(page, "signed-out")).toBeVisible();
      await signIn(page, "several");
      await opened("Constats", true, "several");
      await withoutSessions(async () => {
        await opened("Votre compte", false);
        await expect(page.getByText("Votre compte ne peut pas être lu. Réessayez dans un instant.").filter({ visible: true })).toHaveCount(1);
        expect(await held(page)).toEqual([]);
      });
      // Over for the API alone, then for the web application too.
      await fetch(`${STUB}/__stub/end-sessions`, { method: "POST" });
      await opened("Connexion", false);
      expect(await held(page)).toEqual([]);
      await withEndedSession(page.context());
      await opened("Connexion", false);
      await expect(page.getByRole("main").getByText("Votre session est terminée. Connectez-vous à nouveau.")).toBeVisible();
      expect(await held(page)).toEqual([]);
    });

    test("the menu is announced, and works by the keyboard", { tag: "@dark" }, async ({ page }) => {
      await signIn(page);
      await page.goto(at(COMPANY));
      await page.waitForLoadState("networkidle");
      if (size === "phone") {
        await expect(page.getByRole("dialog")).toHaveCount(0);
        await menuButton(page).focus();
        await page.keyboard.press("Enter");
        await expect(page.getByRole("dialog", { name: "Menu" })).toBeVisible();
      }
      await expect(nav(page)).toHaveCount(1);
      for (const group of ["Opérations", "Pilotage"]) await expect(nav(page).getByRole("group", { name: group })).toHaveCount(1);
      await expect(link(page, HOME)).toHaveAttribute("aria-current", "page");
      await expect(link(page, "Constats")).toHaveCount(0);

      await settled(page);
      await fold(page).focus();
      await page.keyboard.press("Enter");
      await expect(fold(page)).toHaveAttribute("aria-expanded", "true");
      await expect(page).toHaveURL(at(COMPANY));
      await page.keyboard.press("Tab");
      await expect(link(page, "Constats")).toBeFocused();
      const { ratio, detail } = await focusIndicatorRatio(link(page, "Constats"));
      expect(ratio, detail).toBeGreaterThanOrEqual(3);
      await page.keyboard.press("Enter");
      await expect(title(page)).toHaveText("Constats");
      if (size === "phone") {
        await expect(page.getByRole("dialog")).toHaveCount(0);
        await expect(menuButton(page)).toBeFocused();
        await menuButton(page).click();
      }
      await expect(link(page, "Constats")).toHaveAttribute("aria-current", "page");
      await expect(fold(page)).toHaveAttribute("aria-expanded", "true");
    });

    test("a finger reaches every control of the menus", async ({ browser, baseURL }) => {
      await withTouch(browser, { viewport, baseURL }, async (page) => {
        await signIn(page);
        expect(await page.evaluate(() => matchMedia("(pointer: coarse)").matches)).toBe(true);
        await openMenu(page);
        await fold(page).tap();
        await expect(link(page, "Constats")).toBeVisible();
        await settled(page);
        expect(await targetSizes(page)).toEqual([]);
        await openAccount(page);
        expect(await targetSizes(page)).toEqual([]);
        await page.getByRole("menuitem", { name: "Préférences" }).tap();
        await expect(title(page)).toHaveText("Préférences");
        await openMenu(page);
        await companyButton(page).tap();
        await expect(page.getByRole("menuitem", { name: "Mes entreprises" })).toBeVisible();
        expect(await targetSizes(page)).toEqual([]);
        await page.getByRole("menuitem", { name: "Mes entreprises" }).tap();
        await expect(title(page)).toHaveText("Mes entreprises");
      });
    });

    for (const [opener, open, item] of [["account", openAccount, "Mon profil"], ["company", openCompany, "Mes entreprises"]] as const) for (const [person, heading] of [
      ["none", "Vous n'avez pas encore d'entreprise sur Rocelis."],
      ["ended-meanwhile", "Connexion"],
    ]) {
      test(`a menu opened during the first read leaves with the layout: the ${opener}'s, ${person}`, async ({ page }) => {
        // One read, or two one after the other, within the 5s the server gives them.
        await setStub({ person, delayMs: person === "none" ? 4000 : 2000 });
        await page.goto("/");
        await page.getByRole("button", { name: "Se connecter" }).click();
        await expect(state(page, "signed-in")).toContainText("Lecture en cours");
        await openMenu(page);
        // The product's menu, open before the read ends.
        await expect((await open(page)).getByRole("menuitem", { name: item })).toBeVisible();
        await expect(title(page)).toHaveText(heading, { timeout: 10_000 });
        await expect(page.getByRole("menu")).toHaveCount(0);
        await expect(page.getByRole("dialog")).toHaveCount(0);
        await expect(nav(page)).toHaveCount(0);
        await accountButton(page).click();
        await expect(page.getByRole("menuitem")).toHaveCount(2);
      });
    }

    for (const target of [SITES, COMPANIES, COMPANY]) test(`another person's names are never shown, from the click on an entry on: ${target}`, async ({ page, context }) => {
      await signIn(page);
      for (const path of [COMPANIES, COMPANY, CONSTATS]) {
        await press(page, entry(path));
        await expect(title(page)).toHaveText(entry(path).label);
      }
      await page.waitForLoadState("networkidle");
      const tab = await context.newPage();
      await tab.goto("/");
      await choose(tab, "Se déconnecter");
      await expect(state(tab, "signed-out")).toBeVisible();
      await signIn(tab, "same-name");

      const { open, opened } = gate();
      await page.route((url) => url.origin === WEB, async (route) => {
        if (route.request().headers()["x-page-read"]) await opened;
        await route.continue().catch(() => {});
      });
      await press(page, entry(target));
      await expect(title(page)).toHaveText(entry(target).label);
      expect(await held(page)).toEqual([]);
      await openMenu(page);
      expect(await held(page)).toEqual([]);
      open();
      await expect(menuCompany(page)).toHaveText("Kouadio BTP");
      expect(await held(page)).toEqual([]);
    });

    test("a session that turns out to be over leaves nothing of the layout, nor of the company", async ({ page, context }) => {
      await signIn(page);
      await press(page, entry(COMPANIES));
      await expect(title(page)).toHaveText("Mes entreprises");
      await context.clearCookies();
      await press(page, entry(SITES));
      await expect(title(page)).toHaveText("Bienvenue");
      await expect(nav(page).or(menuButton(page))).toHaveCount(0);
      expect(await held(page)).toEqual([]);
    });

    test("after signing out, no name stays, going back included", async ({ page }) => {
      await signIn(page);
      for (const path of [COMPANIES, SITES]) {
        await press(page, entry(path));
        await expect(title(page)).toHaveText(entry(path).label);
      }
      await choose(page, "Se déconnecter");
      await expect(state(page, "signed-out")).toBeVisible();
      expect(await held(page)).toEqual([]);
      await page.goBack();
      await expect(page).toHaveURL(COMPANIES);
      await expect(title(page)).toHaveText("Bienvenue");
      expect(await held(page)).toEqual([]);
    });
  });
}

test("the phone's menu is closed by a choice, by Escape and by a press outside it", async ({ page }) => {
  await signIn(page);
  for (const close of [
    () => page.keyboard.press("Escape"),
    // From an entry reached by the keyboard, and from the account's menu, one more Escape is enough.
    async () => {
      await page.keyboard.press("Tab");
      await page.keyboard.press("Tab");
      await page.keyboard.press("Escape");
    },
    async () => {
      await openAccount(page);
      await page.keyboard.press("Escape");
      await expect(page.getByRole("menu")).toHaveCount(0);
      await page.keyboard.press("Escape");
    },
    () => page.mouse.click(370, 500),
    () => link(page, "Chantiers").click(),
    () => link(page, "Chantiers").click(),
  ]) {
    await openMenu(page);
    await close();
    await expect(page.getByRole("dialog")).toHaveCount(0);
    await expect(menuButton(page)).toBeFocused();
  }
  await expect(title(page)).toHaveText("Chantiers");
});

test("choosing the appearance on a phone applies it, and closes the menu", { tag: "@dark" }, async ({ page }, testInfo) => {
  await signIn(page);
  const [label, wanted] = testInfo.project.name === "light" ? ["Sombre", "dark"] : ["Clair", "light"];
  await (await openAccount(page)).getByRole("menuitemradio", { name: label }).click();
  await expect.poll(() => page.evaluate(() => getComputedStyle(document.documentElement).colorScheme)).toBe(wanted);
  await expect(page.getByRole("menu")).toHaveCount(0);
  await expect(page.getByRole("dialog")).toHaveCount(0);
  await expect(menuButton(page)).toBeFocused();
  await expect(page).toHaveURL(at(COMPANY));
});

test("the phone's menu, open when the window becomes wide, leaves the page free", async ({ page }) => {
  await signIn(page);
  await openMenu(page);
  await openAccount(page);
  await page.setViewportSize(DESKTOP);
  await expect(page.getByRole("dialog")).toHaveCount(0);
  await expect(page.getByRole("menu")).toHaveCount(0);
  await link(page, "Chantiers").click();
  await expect(title(page)).toHaveText("Chantiers");
});

test("two entries that follow each other are 4px apart, in the menu open, folded and on a phone", async ({ page }) => {
  await page.setViewportSize(DESKTOP);
  await signIn(page, "one");
  const gaps = async () => {
    await settled(page);
    return page.evaluate(() =>
      Array.from(document.querySelectorAll("[data-side-menu] ul"))
        .filter((list) => list.checkVisibility())
        .flatMap((list) => {
          const boxes = Array.from(list.children).map((entry) => entry.getBoundingClientRect());
          return boxes.slice(1).map((box, index) => Math.round((box.top - boxes[index].bottom) * 100) / 100);
        }),
    );
  };
  const open = await gaps();
  await menuButton(page).click();
  await expect(page.locator('[data-slot="sidebar"][data-collapsible="icon"]')).toHaveCount(1);
  const folded = await gaps();
  await menuButton(page).click();
  await page.setViewportSize(VIEWPORTS[0].viewport);
  await openMenu(page);
  for (const measured of [open, folded, await gaps()]) {
    expect(measured.length).toBeGreaterThan(3);
    expect(new Set(measured)).toEqual(new Set([4]));
  }
});

test("the layout has the measures of shadcn/ui's dashboard-01", { tag: "@dark" }, async ({ page }) => {
  const box = async (selector: string) => (await page.locator(selector).filter({ visible: true }).first().boundingBox())!;
  await page.setViewportSize({ width: 1920, height: 800 });
  await signIn(page);
  await page.goto(at(COMPANY));
  await page.waitForLoadState("networkidle");
  // 288px, its margins included; the page is a sheet beside it, 8px from the window's edges.
  expect(await box("[data-side-menu]")).toEqual({ x: 8, y: 8, width: 272, height: 784 });
  expect(await box("main")).toEqual({ x: 288, y: 8, width: 1624, height: 784 });
  expect((await box("main header > div")).height).toBe(48);
  await expect(title(page)).toHaveCSS("font-size", "16px");
  await expect(title(page)).toHaveCSS("font-weight", "500");
  const create = (await page.getByRole("banner").getByRole("link").boundingBox())!;
  expect([create.x + create.width, create.height]).toEqual([1888, 28]);
  // The page stands out from the menu.
  const colour = (selector: string) => page.locator(selector).filter({ visible: true }).first().evaluate((element) => getComputedStyle(element).backgroundColor);
  expect(await colour("main")).not.toBe(await colour('[data-slot="sidebar-inner"]'));
  const current = link(page, HOME);
  expect((await current.boundingBox())!.height).toBe(32);
  await expect(current).toHaveCSS("font-size", "14px");
  await expect(current).toHaveCSS("font-weight", "500");
  expect((await current.locator("svg").boundingBox())!.width).toBe(16);

  // The product's line as there, and the company's place, a card of 52px.
  expect(await box("[data-side-menu] [data-mark]")).toEqual({ x: 22, y: 22, width: 20, height: 20 });
  expect((await box("[data-company-place]")).height).toBe(52);
  // Its third bar in the brand's colour, the others in the text's.
  const fills = await page.locator("[data-side-menu] [data-mark]").evaluate((mark) => {
    const probe = mark.appendChild(document.createElementNS("http://www.w3.org/2000/svg", "rect"));
    const fillOf = (element: Element) => getComputedStyle(element).fill;
    const wanted = ["currentColor", "currentColor", "var(--brand)"].map((fill) => ((probe.style.fill = fill), fillOf(probe)));
    probe.remove();
    return { drawn: Array.from(mark.querySelectorAll("rect"), fillOf), wanted };
  });
  expect(fills.drawn).toEqual(fills.wanted);
  expect(fills.wanted[2]).not.toBe(fills.wanted[0]);

  // Folded: 48px and its margins, and the page takes the room.
  await menuButton(page).click();
  await settled(page);
  expect((await box("[data-side-menu]")).width).toBe(50);
  expect(await box("main")).toEqual({ x: 72, y: 8, width: 1840, height: 784 });
  await menuButton(page).click();
  await settled(page);

  // The entries alone scroll, in a low window; the menu stays while the page scrolls.
  await page.setViewportSize({ width: 1280, height: 420 });
  await link(page, "Rapports").scrollIntoViewIfNeeded();
  await expect(menuCompany(page)).toBeInViewport({ ratio: 1 });
  await expect(accountButton(page)).toBeInViewport({ ratio: 1 });
  await link(page, "Rapports").click();
  await expect(title(page)).toHaveText("Rapports");
  // Lower than that page.
  await page.setViewportSize({ width: 1280, height: 280 });
  await page.mouse.move(900, 200);
  await page.mouse.wheel(0, 200);
  await expect.poll(() => page.evaluate(() => scrollY)).toBeGreaterThan(0);
  expect((await box("[data-side-menu]")).y).toBe(8);

  // Under 768px the menu is a sheet.
  await page.setViewportSize({ width: 768, height: 800 });
  await expect(nav(page)).toBeVisible();
  await page.setViewportSize({ width: 767, height: 800 });
  await expect(menuButton(page)).toBeVisible();
  await expect(nav(page)).toHaveCount(0);
});

test("« Nouveau chantier » keeps its words where they fit beside the whole title, and its name everywhere", { tag: "@dark" }, async ({ page }, testInfo) => {
  await signIn(page);
  const create = page.getByRole("banner").getByRole("link", { name: "Nouveau chantier", exact: true });
  for (const [width, words] of [[390, true], [368, true], [360, false], [320, false]] as const) {
    await page.setViewportSize({ width, height: 700 });
    await settled(page);
    await expect(create).toBeInViewport({ ratio: 1 });
    await expect(create.locator("svg")).toBeVisible();
    expect((await create.locator("span").boundingBox())!.width > 1, `${width}px`).toBe(words);
    expect(await ruleDefects(page)).toEqual([]);
    expect(await title(page).evaluate((element) => element.scrollWidth - element.clientWidth)).toBe(0);
  }
  await page.screenshot({ path: `test-results/screens/${testInfo.project.name}-narrow-menu-home.png` });
});

test.describe("folded to its icons", () => {
  test.use({ viewport: DESKTOP });
  const foldMenu = async (page: Page) => {
    await menuButton(page).click();
    await expect(page.locator('[data-slot="sidebar"][data-collapsible="icon"]')).toHaveCount(1);
    await page.mouse.move(700, 500);
    await settled(page);
  };
  const PLACE = "Mes entreprises";
  const ICONS = [PLACE, ...shownMenu().groups.flatMap(({ items }) => items.map(({ label }) => label)), "Votre compte"];
  const icon = (page: Page, label: string) => label === PLACE ? companyButton(page) : nav(page).getByRole("link", { name: label, exact: true }).or(nav(page).getByRole("button", { name: label, exact: true }));

  for (const [name, person, path, current] of [
    ["home", "one", at(COMPANY), HOME],
    ["long-name", "long-name", at(COMPANY, "long-name"), HOME],
    ["wide-initials", "wide-initials", at(COMPANY, "wide-initials"), HOME],
    ["not-ready", "one", at(CONSTATS), "Sécurité"],
    ["last-of-a-group", "several", at(DOCUMENTS, "several"), "Documents"],
  ]) {
    test(`it meets the rules, cuts no text and shows where the person is: ${name}`, { tag: "@dark" }, async ({ page }, testInfo) => {
      await signIn(page, person);
      await page.goto(path);
      await page.waitForLoadState("networkidle");
      await foldMenu(page);
      await page.screenshot({ path: `test-results/screens/${testInfo.project.name}-desktop-menu-folded-${name}.png` });
      expect(await seenInMenu(page)).toEqual([]);
      await expect(nav(page).locator("[data-mark]")).toBeInViewport({ ratio: 1 });
      await expect(companyInitials(page)).toHaveText([{ one: "ET", several: "ET", "long-name": "SC", "wide-initials": "WF" }[person]!]);
      // Whole in their square, which cuts what is wider.
      for (const initials of await companyInitials(page).all()) {
        const [text, square] = await initials.evaluate((element) => [element, element.parentElement!].map((one) => one.getBoundingClientRect()).map(({ left, right }) => ({ left, right })));
        expect(text.left).toBeGreaterThanOrEqual(square.left);
        expect(text.right).toBeLessThanOrEqual(square.right);
      }
      await expect(companyInitials(page)).toBeInViewport({ ratio: 1 });
      await expect(accountButton(page).locator("svg").first()).toBeInViewport({ ratio: 1 });
      // One entry alone is marked, for the eye and for a screen reader.
      await expect(nav(page).locator("[aria-current]")).toHaveCount(1);
      await expect(icon(page, current)).toHaveAttribute("aria-current", current === "Sécurité" ? "true" : "page");
      const fills = await Promise.all(ICONS.map((label) => icon(page, label).evaluate((element) => getComputedStyle(element).backgroundColor)));
      expect(ICONS.filter((_, index) => fills[index] !== "rgba(0, 0, 0, 0)")).toEqual([current]);
      await meetsTheRules(page);

      // Kept from one page to the next, and in the first answer of a page loaded again.
      await page.reload({ waitUntil: "commit" });
      await expect(nav(page)).toBeVisible();
      expect(await seenInMenu(page)).toEqual([]);
    });
  }

  test("each icon says its name, under the mouse and by the keyboard", { tag: "@dark" }, async ({ page }, testInfo) => {
    await signIn(page);
    await foldMenu(page);
    for (const label of ICONS) {
      await icon(page, label).hover();
      await expect(tooltip(page)).toHaveText([label]);
    }
    await icon(page, "Documents").hover();
    await expect(tooltip(page)).toHaveText(["Documents"]);
    await settled(page);
    await page.screenshot({ path: `test-results/screens/${testInfo.project.name}-desktop-menu-folded-tooltip.png` });
    expect(await axeDefects(page, '[data-slot="tooltip-content"]')).toEqual({ violations: [], undecidedContrast: [] });
    await page.mouse.move(700, 500);
    await expect(tooltip(page)).toHaveCount(0);

    // One stop for each icon, in the menu's order, with its focus drawn.
    await icon(page, ICONS[1]).focus();
    await page.keyboard.press("Shift+Tab");
    for (const [index, label] of ICONS.entries()) {
      if (index) await page.keyboard.press("Tab");
      await expect(icon(page, label)).toBeFocused();
      await expect(tooltip(page)).toHaveText([label]);
      const { ratio, detail } = await focusIndicatorRatio(icon(page, label));
      expect(ratio, `${label}: ${detail}`).toBeGreaterThanOrEqual(3);
    }
  });

  test("the company's place opens « Mes entreprises »", { tag: "@dark" }, async ({ page }, testInfo) => {
    await signIn(page);
    await foldMenu(page);
    const menu = await openCompany(page);
    await page.screenshot({ path: `test-results/screens/${testInfo.project.name}-desktop-menu-folded-company.png` });
    expect(await ruleDefects(page)).toEqual([]);
    expect(await axeDefects(page, "[data-company-panel]")).toEqual({ violations: [], undecidedContrast: [] });
    await menu.getByRole("menuitem", { name: "Mes entreprises" }).click();
    await expect(title(page)).toHaveText("Mes entreprises");
    await expect(page.locator('[data-slot="sidebar"][data-collapsible="icon"]')).toHaveCount(1);
  });

  test("« Sécurité » opens the menu on its entries, by a press and by the keyboard", async ({ page }) => {
    await signIn(page);
    for (const path of [at(COMPANY), at(CONSTATS)]) {
      await page.goto(path);
      await page.waitForLoadState("networkidle");
      for (const act of [() => fold(page).click(), async () => { await fold(page).focus(); await page.keyboard.press("Enter"); }]) {
        await foldMenu(page);
        await expect(fold(page)).toHaveAttribute("aria-expanded", "false");
        await expect(link(page, "Constats")).toHaveCount(0);
        await act();
        await expect(page.locator('[data-slot="sidebar"][data-state="expanded"]')).toHaveCount(1);
        await expect(fold(page)).toHaveAttribute("aria-expanded", "true");
        await expect(link(page, "Causeries sécurité")).toBeInViewport({ ratio: 1 });
        await expect(page).toHaveURL(path);
        await expect(page.locator('[data-slot="sidebar"][data-state="expanded"]')).toHaveCount(1);
      }
    }
    // Open, a press folds the entries and leaves the menu open.
    await fold(page).click();
    await expect(fold(page)).toHaveAttribute("aria-expanded", "false");
    await expect(link(page, "Documents")).toBeVisible();
  });

  test("it works by the keyboard: the shortcut, an entry, the account's menu", { tag: "@dark" }, async ({ page }, testInfo) => {
    await signIn(page);
    const state = (value: string) => expect(page.locator(`[data-slot="sidebar"][data-state="${value}"]`)).toHaveCount(1);
    await page.keyboard.press("Control+b");
    await state("collapsed");
    await icon(page, "Documents").focus();
    await page.keyboard.press("Enter");
    await expect(title(page)).toHaveText("Documents");
    await state("collapsed");
    await accountButton(page).focus();
    await page.keyboard.press("Enter");
    const menu = page.locator('[role="menu"][data-open]');
    await expect(menu).toBeVisible();
    await settled(page);
    await page.screenshot({ path: `test-results/screens/${testInfo.project.name}-desktop-menu-folded-account.png` });
    expect(await ruleDefects(page)).toEqual([]);
    expect(await axeDefects(page, '[role="menu"]')).toEqual({ violations: [], undecidedContrast: [] });
    await page.keyboard.press("Home");
    await expect(menu.getByRole("menuitem", { name: "Mon profil" })).toBeFocused();
    expect(await itemFocusDefects(menu.getByRole("menuitem", { name: "Mon profil" }))).toEqual([]);
    await page.keyboard.press("Escape");
    await expect(accountButton(page)).toBeFocused();
    await page.keyboard.press("Control+b");
    await state("expanded");
  });

  test("a finger reaches every icon on a wide touch screen", async ({ browser, baseURL }) => {
    await withTouch(browser, { viewport: DESKTOP, baseURL }, async (page) => {
      await signIn(page);
      await menuButton(page).tap();
      await expect(page.locator('[data-slot="sidebar"][data-collapsible="icon"]')).toHaveCount(1);
      await settled(page);
      expect(await targetSizes(page)).toEqual([]);
      for (const label of ["Mes tâches", "Documents", "Rapports", "Tableaux de bord"]) {
        await icon(page, label).tap();
        await expect(title(page)).toHaveText(label);
      }
    });
  });
});

test("the appearance is chosen in the account's menu, and kept on the device without a cookie", { tag: "@dark" }, async ({ page, context }, testInfo) => {
  await page.setViewportSize(DESKTOP);
  await signIn(page);
  const cookies = async () => (await context.cookies()).map(({ name }) => name).sort();
  const before = await cookies();
  const scheme = () => page.evaluate(() => getComputedStyle(document.documentElement).colorScheme);
  const device = testInfo.project.name;
  expect(await scheme()).toBe(device);
  for (const [label, wanted] of [["Sombre", "dark"], ["Clair", "light"]]) {
    await (await openAccount(page)).getByRole("menuitemradio", { name: label }).click();
    await expect.poll(scheme).toBe(wanted);
    await page.reload();
    expect(await scheme()).toBe(wanted);
    await expect((await openAccount(page)).getByRole("menuitemradio", { name: label })).toBeChecked();
    await page.keyboard.press("Escape");
  }
  await (await openAccount(page)).getByRole("menuitemradio", { name: "Comme l'appareil" }).click();
  await expect.poll(scheme).toBe(device);
  expect(await cookies()).toEqual(before);
});

test("an address that left the menu is not found", async ({ page }) => {
  await signIn(page);
  for (const path of ["/equipes", "/parametres", "/langue", "/preferences-de-notification"]) {
    expect((await page.request.get(path)).status(), path).toBe(404);
  }
});

async function withTouch(browser: Browser, options: Parameters<Browser["newContext"]>[0], run: (page: Page) => Promise<void>) {
  const context = await browser.newContext({ ...options, hasTouch: true, isMobile: true, locale: "fr-FR", extraHTTPHeaders: fromEdge(test.info().testId) });
  try {
    await run(await context.newPage());
  } finally {
    await context.close();
  }
}
