import { type BrowserContext, chromium, expect, type Page } from "@playwright/test";

import { COMPANY } from "../src/lib/company-address";
import { accountButton, at, choose, companyButton, companyInitials, expectCompany, gate, menuButton, menuCompany, namesHeld, openAccount, openCompany, openMenu, push, state } from "./checks";
import { fromEdge, test } from "./test";

// A tab is returned to, without any navigation in it, after another person has signed in from another tab of
// the same browser (issue #574): the names leave at once, the page is read again, and names are shown only from
// that read. Playwright keeps every tab focused and visible: the events are sent as the browser sends them.
const WEB = "http://127.0.0.1:3100";
const STUB = "http://127.0.0.1:4010";
const FIRST = ["Entreprise de test", "Chantier Nord"];
const SECOND = "Kouadio BTP";
const SITES = `${COMPANY}/sites`;
const NO_COMPANY = "Vous n'avez pas encore d'entreprise sur Rocelis.";

const VIEWPORTS = [
  { size: "phone", viewport: { width: 390, height: 844 } },
  { size: "desktop", viewport: { width: 1280, height: 800 } },
];
const RETURNS = ["visibilitychange", "focus", "pageshow"] as const;
type Return = (typeof RETURNS)[number];

const title = (page: Page) => page.getByRole("heading", { level: 1 });
const fold = (page: Page) => page.getByRole("button", { name: "Sécurité", exact: true });

async function setStub(data: { person?: string; delayMs?: number; available?: boolean } = {}) {
  expect((await fetch(`${STUB}/__stub/state`, { method: "POST", body: JSON.stringify(data) })).status).toBe(204);
}
test.beforeEach(() => setStub());
test.afterEach(() => setStub());

async function signIn(page: Page, person: string) {
  await setStub({ person });
  await page.goto("/");
  await page.getByRole("button", { name: "Se connecter" }).click();
  await expect(state(page, "signed-in")).toBeVisible();
  await expect(title(page)).toBeVisible();
  await page.waitForLoadState("networkidle");
}

/** In another tab, the person there signs out and `person` signs in; the first tab is left as it is. */
async function anotherSignsIn(context: BrowserContext, person: string) {
  const tab = await context.newPage();
  await tab.goto("/");
  // Where the account's menu is depends on the answer: a person without a company has no product's menu.
  await expect(state(tab, "signed-in")).toBeVisible();
  await tab.waitForLoadState("networkidle");
  await choose(tab, "Se déconnecter");
  await expect(state(tab, "signed-out")).toBeVisible();
  await signIn(tab, person);
  return tab;
}

/** Goes to an entry by the menu, before anyone else signs in. */
async function visit(page: Page, path: string) {
  await openMenu(page);
  await page.getByRole("navigation").locator(`a[href="${path}"]`).filter({ visible: true }).click();
  await expect(page).toHaveURL(path);
  await page.waitForLoadState("networkidle");
}
async function visitCompanies(page: Page) {
  await (await openCompany(page)).getByRole("menuitem", { name: "Mes entreprises" }).click();
  await expect(page).toHaveURL("/account/companies");
  await page.waitForLoadState("networkidle");
}

/** Who stays on that page: a person's only company is opened. Both hold the names of FIRST. */
const personOn = (path: string) => (path === "/" ? "two-companies" : "one");

/** `/` again, which no entry of the menu leads to. */
async function home(page: Page) {
  await push(page, "/");
  await expect(page).toHaveURL("/");
  await page.waitForLoadState("networkidle");
}

const held = (page: Page, names = FIRST) => page.evaluate(namesHeld, names);

/** Returns to the tab, and says where the names still are in the very task of the event. */
function comeBack(page: Page, how: Return, names = FIRST): Promise<string[]> {
  return page.evaluate(
    ([event, wanted, find]) => {
      if (event === "focus") window.dispatchEvent(new Event("focus"));
      if (event === "pageshow") window.dispatchEvent(new PageTransitionEvent("pageshow", { persisted: true }));
      if (event === "visibilitychange") {
        Object.defineProperty(document, "visibilityState", { value: "hidden", configurable: true });
        document.dispatchEvent(new Event("visibilitychange"));
        delete (document as { visibilityState?: string }).visibilityState;
        document.dispatchEvent(new Event("visibilitychange"));
      }
      return (new Function(`return (${find})`)() as (names: string[]) => string[])(wanted as string[]);
    },
    [how, names, namesHeld.toString()] as const,
  );
}

type Answer = "real" | "refused" | "gateway" | "forbidden" | "cut" | "held";
/** Decides what each read of the page shown gets; gives the reads made. */
async function readsOf(page: Page, answer: (index: number) => Answer | Promise<Answer>) {
  const reads: string[] = [];
  await page.route(
    (url) => url.origin === WEB,
    async (route) => {
      const request = route.request();
      if (!request.headers()["x-page-read"]) return route.fallback();
      reads.push(new URL(request.url()).pathname);
      const kind = await answer(reads.length - 1);
      if (kind === "refused") return route.abort("connectionrefused").catch(() => {});
      if (kind === "gateway") return route.fulfill({ status: 502, contentType: "text/html", body: "<h1>Bad gateway</h1>" }).catch(() => {});
      if (kind === "forbidden") return route.fulfill({ status: 403, contentType: "text/html", body: "<h1>Forbidden</h1>" }).catch(() => {});
      if (kind === "cut") return route.continue({ url: `${STUB}/__stub/cut` }).catch(() => {});
      if (kind === "held") return;
      return route.continue().catch(() => {});
    },
  );
  return reads;
}

/** Notes the names held at each image drawn from now on; `seen` gives them, and `during` limits it to a moment. */
const watchNames = (page: Page, names = FIRST, during = "true") =>
  page.evaluate(
    ([wanted, find, when]) => {
      const holds = new Function(`return (${find})`)() as (names: string[]) => string[];
      const now = new Function(`return ${when}`) as () => boolean;
      const kept = window as unknown as { __seen: string[]; __images: number };
      [kept.__seen, kept.__images] = [[], 0];
      const look = () => {
        if (now()) {
          kept.__images += 1;
          kept.__seen.push(...holds(wanted as string[]));
        }
        requestAnimationFrame(look);
      };
      requestAnimationFrame(look);
    },
    [names, namesHeld.toString(), during] as const,
  );
async function noneSeen(page: Page) {
  const { seen, images } = await page.evaluate(() => {
    const { __seen, __images } = window as unknown as { __seen: string[]; __images: number };
    return { seen: __seen, images: __images };
  });
  expect(images).toBeGreaterThan(0);
  expect(seen).toEqual([]);
}

/** The place and size of what is on screen. */
const places = (page: Page) =>
  page.evaluate(() =>
    Array.from(document.querySelectorAll("nav, [data-kept-place], nav a, nav button, h1, main, main p, header > div"))
      .filter((element) => element.checkVisibility() && !element.closest("[data-kept-place] > *"))
      .map((element) => {
        const { x, y, width, height } = element.getBoundingClientRect();
        return [element.tagName, x, y, width, height].join(" ");
      }),
  );

/** A mark on the document itself, which a page loaded again does not have. */
const mark = (page: Page) => page.evaluate(() => void ((window as { __same?: boolean }).__same = true));
const same = (page: Page) => page.evaluate(() => (window as { __same?: boolean }).__same === true);

const PAGES = [
  { name: "Vue d'ensemble", open: async (page: Page) => { await visitCompanies(page); await visit(page, at(COMPANY)); } },
  { name: "Mes entreprises", open: visitCompanies },
  { name: "Constats", open: async (page: Page) => { await visitCompanies(page); await openMenu(page); await fold(page).click(); await visit(page, at(`${COMPANY}/safety/constats`)); } },
];

for (const { size, viewport } of VIEWPORTS) {
  test.describe(size, () => {
    test.use({ viewport });

    for (const how of RETURNS) {
      for (const { name, open } of PAGES) {
        test(`on ${name}, ${how}: the former names leave at once, nothing moves, and only the new person's come`, async ({ page, context }) => {
          await signIn(page, "one");
          await open(page);
          await expect(title(page)).toHaveText(name);
          await expectCompany(page, FIRST[0]);
          // On a phone the names are in the menu while it is open, and in the page « Mes entreprises », seen with the menu closed.
          const inPage = size === "phone" && name === "Mes entreprises";
          if (!inPage) await openMenu(page);
          await mark(page);
          await anotherSignsIn(context, "same-name");
          expect(await held(page)).not.toEqual([]);
          // The initials are found too, which the checks below then find gone.
          if (!inPage) expect(await held(page)).toContain("initials: ET");

          const { open: release, opened } = gate();
          const reads = await readsOf(page, () => opened.then(() => "real" as const));
          const before = await places(page);
          expect(await comeBack(page, how)).toEqual([]);
          await expect.poll(() => reads.length).toBeGreaterThan(0);
          expect(await held(page)).toEqual([]);
          expect(await places(page)).toEqual(before);
          release();
          if (name === "Mes entreprises") await expect(page.getByRole("main").getByRole("listitem")).toHaveText([SECOND]);
          if (inPage) await openMenu(page);
          await expect(menuCompany(page)).toHaveText(SECOND);
          await expect(companyInitials(page)).toHaveText("KB");
          expect(await held(page)).toEqual([]);
          expect(await same(page)).toBe(true);
          // Nothing but the page itself was asked.
          expect(new Set(reads)).toEqual(new Set([new URL(page.url()).pathname]));
        });
      }
    }

    test("the menus opened before stay open, the focus and the unfolded entries too", async ({ page, context }) => {
      await signIn(page, "one");
      await anotherSignsIn(context, "same-name");
      const nav = await openMenu(page);
      await fold(page).filter({ visible: true }).click();
      const entry = nav.getByRole("link", { name: "Constats", exact: true });
      await entry.focus();
      for (const how of RETURNS) await comeBack(page, how);
      await expect(menuCompany(page)).toHaveText(SECOND);
      await expect(nav).toBeVisible();
      await expect(entry).toBeVisible();
      await expect(entry).toBeFocused();

      const menu = await openAccount(page);
      await page.keyboard.press("Home");
      const item = menu.getByRole("menuitem", { name: "Mon profil" });
      await expect(item).toBeFocused();
      const { open: release, opened } = gate();
      const reads = await readsOf(page, () => opened.then(() => "real" as const));
      expect(await comeBack(page, "focus", [SECOND])).toEqual([]);
      await expect.poll(() => reads.length).toBeGreaterThan(0);
      await expect(menu).toBeVisible();
      release();
      await expect(menuCompany(page)).toHaveText(SECOND);
      await expect(menu).toBeVisible();
      await expect(item).toBeFocused();
    });

    test("the company's panel stays open, the focus on its item, and holds neither name nor initials", async ({ page, context }) => {
      await signIn(page, "one");
      await expectCompany(page, FIRST[0]);
      await anotherSignsIn(context, "same-name");
      const menu = await openCompany(page);
      await page.keyboard.press("Home");
      await page.keyboard.press("ArrowDown");
      const item = menu.getByRole("menuitem", { name: "Mes entreprises" });
      await expect(item).toBeFocused();
      expect(await held(page)).toContain("initials: ET");
      const { open: release, opened } = gate();
      const reads = await readsOf(page, () => opened.then(() => "real" as const));
      expect(await comeBack(page, "focus")).toEqual([]);
      await watchNames(page);
      await expect.poll(() => reads.length).toBeGreaterThan(0);
      expect(await held(page, [...FIRST, SECOND])).toEqual([]);
      await expect(item).toBeFocused();
      release();
      await expect(menuCompany(page)).toHaveText(SECOND);
      await expect(companyInitials(page)).toHaveText("KB");
      await expect(menu.getByRole("menuitem").first()).toContainText(SECOND);
      await expect(item).toBeFocused();
      await noneSeen(page);
    });

    // `alike` has three companies of one name, told apart by a workspace or a reference.
    for (const next of ["alike", "three", "same-name"]) test(`the panel keeps the focus that a company had, without its name nor what told it apart: then ${next}`, async ({ page, context }) => {
      await signIn(page, "alike");
      await anotherSignsIn(context, next);
      const menu = await openCompany(page);
      await page.keyboard.press("Home");
      await page.keyboard.press("ArrowDown");
      await expect(menu.getByRole("menuitem").nth(1)).toBeFocused();
      const former = ["Kouassi BTP", "Chantier Nord", "Réf."];
      const { open: release, opened } = gate();
      const reads = await readsOf(page, () => opened.then(() => "real" as const));
      expect(await comeBack(page, "focus", former)).toEqual([]);
      await expect.poll(() => reads.length).toBeGreaterThan(0);
      expect(await held(page, former)).toEqual([]);
      await expect(menu).toBeVisible();
      await expect(menu.getByRole("menuitem").nth(1)).toBeFocused();
      // Without its name it takes no press.
      const url = page.url();
      await page.keyboard.press("Enter");
      await expect(menu).toBeVisible();
      expect(page.url()).toBe(url);
      release();
      await expect(menu.getByRole("group", { name: "Entreprises" }).getByRole("menuitem")).toHaveCount(next === "same-name" ? 1 : 3);
      await expect(menu.getByRole("group", { name: "Entreprises" }).getByRole("menuitem").first()).toContainText(next === "same-name" ? SECOND : "Kouassi BTP");
      await expect(menu).toBeVisible();
      expect(await page.evaluate(() => !!document.activeElement?.closest("[data-company-panel]"))).toBe(true);
      await page.keyboard.press("ArrowDown");
      await expect(menu.locator('[role="menuitem"]:focus')).toHaveCount(1);
    });

    test("the site header keeps the place of the company, and the title does not move", async ({ page, context }) => {
      await signIn(page, "three");
      await page.goto(at(SITES, "three"));
      const label = page.locator("[data-header-company]");
      await expect(label).toHaveText("Kouassi BTP");
      await anotherSignsIn(context, "three");
      const { open: release, opened } = gate();
      const reads = await readsOf(page, () => opened.then(() => "real" as const));
      const before = [await title(page).boundingBox(), await page.locator("main p").filter({ hasText: "Tous les chantiers" }).first().boundingBox()];
      expect(await comeBack(page, "focus", ["Kouassi BTP"])).toEqual([]);
      await expect.poll(() => reads.length).toBeGreaterThan(0);
      await expect(label).toHaveCount(0);
      await expect(page.getByRole("banner").getByText("/", { exact: true })).toHaveCount(0);
      expect([await title(page).boundingBox(), await page.locator("main p").filter({ hasText: "Tous les chantiers" }).first().boundingBox()]).toEqual(before);
      release();
      await expect(label).toHaveText("Kouassi BTP");
      expect(await title(page).boundingBox()).toEqual(before[0]);
    });

    for (const [first, then, count] of [["three", "seven", 7], ["seven", "three", 3]] as const) test(`the open panel has a search when the companies just read need one: ${first}, then ${then}`, async ({ page, context }) => {
      await signIn(page, first);
      await anotherSignsIn(context, then);
      const menu = await openCompany(page);
      await expect(menu.getByRole("searchbox")).toHaveCount(first === "seven" ? 1 : 0);
      expect(await comeBack(page, "focus", ["Kouassi BTP"])).toEqual([]);
      await expect(menu.getByRole("group", { name: "Entreprises" }).getByRole("menuitem")).toHaveCount(count);
      await expect(menu).toContainText("Kouassi BTP");
      await expect(menu.getByRole("searchbox")).toHaveCount(then === "seven" ? 1 : 0);
      await expect.poll(() => page.evaluate(() => !!document.activeElement?.closest("[data-company-panel]"))).toBe(true);
      // The arrows go on from there, and Escape gives the focus back to the button.
      await page.keyboard.press("ArrowDown");
      await expect(menu.locator("[data-highlighted]")).toHaveCount(1);
      await page.keyboard.press("Escape");
      await expect(menu).toHaveCount(0);
      await expect(companyButton(page)).toBeFocused();
    });

    test("the button, folded to its icons, says no name while the names are read again", async ({ page, context }) => {
      test.skip(size === "phone", "a phone has no folded menu");
      await signIn(page, "one");
      await menuButton(page).click();
      await expect(companyButton(page)).toHaveAccessibleName(new RegExp(`^Entreprise .*${FIRST[0]}`));
      await anotherSignsIn(context, "same-name");
      const { open: release, opened } = gate();
      await readsOf(page, () => opened.then(() => "real" as const));
      expect(await comeBack(page, "focus")).toEqual([]);
      await expect(companyButton(page)).toHaveAccessibleName("Entreprise");
      release();
      await expect(companyButton(page)).toHaveAccessibleName(new RegExp(SECOND));
    });

    test("a name typed in the search goes with the names, and the focus stays there", async ({ page, context }) => {
      await signIn(page, "twenty");
      await anotherSignsIn(context, "seven");
      const menu = await openCompany(page);
      const search = menu.getByRole("searchbox");
      await search.fill("Lagune Construction");
      await expect(menu.getByRole("status")).toHaveText("1 entreprise trouvée");
      const { open: release, opened } = gate();
      const reads = await readsOf(page, () => opened.then(() => "real" as const));
      expect(await comeBack(page, "focus", ["Lagune Construction", "Étanchéité du Littoral"])).toEqual([]);
      await expect.poll(() => reads.length).toBeGreaterThan(0);
      expect(await held(page, ["Lagune Construction", "Étanchéité du Littoral"])).toEqual([]);
      await expect(search).toHaveValue("");
      await expect(search).toBeFocused();
      release();
      await expect(menu.getByRole("group", { name: "Entreprises" }).getByRole("menuitem")).toHaveCount(7);
      await expect(menu).toContainText("Lagune Construction");
      await expect(search).toBeFocused();
    });

    for (const [opener, open] of [["account", openAccount], ["company", openCompany]] as const) for (const [person, shown] of [
      ["several", async (page: Page) => { await expect(page.locator("main li")).toHaveCount(4); await expect(menuCompany(page).or(companyInitials(page))).toHaveCount(0); await expect(companyButton(page)).toHaveText("Mes entreprises"); }],
      ["none", async (page: Page) => { await expect(title(page)).toHaveText("Vous n'avez pas encore d'entreprise sur Rocelis."); expect(await held(page)).toEqual([]); }],
      ["ended-meanwhile", async (page: Page) => { await expect(title(page)).toHaveText("Connexion"); expect(await held(page)).toEqual([]); }],
      ["one", async (page: Page) => { await expect(menuCompany(page)).toContainText(FIRST[0]); }],
    ] as [string, (page: Page) => Promise<void>][]) {
      test(`the new read decides what is shown, the ${opener}'s menu open: ${person}`, async ({ page, context }) => {
        // « / » tells these two apart; a person with one company is on its page.
        await signIn(page, person === "several" || person === "none" ? "two-companies" : "one");
        await anotherSignsIn(context, person);
        const menu = await open(page);
        expect(await comeBack(page, "focus")).toEqual([]);
        await shown(page);
        if (person === "none" || person === "ended-meanwhile") {
          // The menus of the product's layout go with it, and the page answers.
          await expect(menu).toHaveCount(0);
          await expect(page.getByRole("dialog")).toHaveCount(0);
          await expect(page.getByRole("navigation")).toHaveCount(0);
          await accountButton(page).click();
          await expect(page.getByRole("menuitem")).toHaveCount(2);
        } else await expect(menu).toBeVisible();
      });
    }
  });
}

test("signed out in another tab, the first one returned to shows the signed-out page and no name", async ({ page, context }) => {
  await signIn(page, "one");
  const tab = await context.newPage();
  await tab.goto("/");
  await choose(tab, "Se déconnecter");
  await expect(state(tab, "signed-out")).toBeVisible();
  expect(await comeBack(page, "visibilitychange")).toEqual([]);
  await expect(state(page, "signed-out")).toBeVisible();
  expect(await held(page)).toEqual([]);
});

// The read itself fails, everything else answering; then everything does, as behind a gateway.
for (const kind of ["refused", "gateway", "forbidden", "cut", "all-gateway"] as const) {
  test(`a read that fails leaves the page as it is, without names, until one succeeds: ${kind}`, async ({ page, context }) => {
    await page.setViewportSize({ width: 1280, height: 420 });
    await signIn(page, "one");
    await choose(page, "Déconnecter mes autres appareils");
    const message = page.getByRole("banner").getByRole("status");
    await expect(message).toHaveText("Vos autres appareils sont déconnectés.");
    await anotherSignsIn(context, "same-name");
    await mark(page);
    const scroller = page.locator('[data-side-menu] [data-slot="sidebar-content"]');
    await scroller.evaluate((element) => element.scrollTo(0, 60));
    const menu = await openAccount(page);
    const item = menu.getByRole("menuitem", { name: "Préférences" });
    await item.focus();

    let failing = true;
    if (kind === "all-gateway") {
      await page.route((url) => url.origin === WEB, (route) => (failing ? route.fulfill({ status: 502, contentType: "text/html", body: "<h1>Bad gateway</h1>" }) : route.fallback()));
    }
    let asked = 0;
    page.on("request", (request) => void (request.headers()["x-page-read"] && asked++));
    if (kind !== "all-gateway") await readsOf(page, () => (failing ? kind : "real"));
    expect(await comeBack(page, "focus")).toEqual([]);
    await expect.poll(() => asked, { timeout: 10_000 }).toBeGreaterThanOrEqual(3);

    const unchanged = async () => {
      expect(await same(page)).toBe(true);
      expect(page.url()).toBe(`${WEB}${at(COMPANY)}`);
      await expect(menu).toBeVisible();
      await expect(item).toBeFocused();
      await expect(message).toHaveText("Vos autres appareils sont déconnectés.");
      expect(await scroller.evaluate((element) => element.scrollTop)).toBe(60);
    };
    await unchanged();
    expect(await held(page, [...FIRST, SECOND])).toEqual([]);
    await expect(page.locator("[data-side-menu]").getByText("La connexion manque.")).toBeVisible();
    failing = false;
    await expect(menuCompany(page)).toHaveText(SECOND, { timeout: 10_000 });
    await unchanged();
    expect(await held(page)).toEqual([]);
  });
}

test("the application says itself that a page is gone, in the form the router reads", async ({ page }) => {
  await signIn(page, "one");
  const answer = await page.request.get("/no-such-page", { headers: { rsc: "1" } });
  expect([answer.status(), answer.headers()["content-type"]]).toEqual([404, "text/x-component"]);
});

test("with no connection for a while, the page says so in the place of the names", async ({ page, context }) => {
  await signIn(page, "several");
  await context.setOffline(true);
  const [list, another] = [page.locator("main [data-kept-place]"), page.getByRole("link", { name: "Créer une autre entreprise" })];
  const before = [await list.boundingBox(), await another.boundingBox()];
  await comeBack(page, "focus");
  await expect(page.getByText("La connexion manque. Cette page sera relue dès son retour.")).toBeVisible({ timeout: 10_000 });
  expect(await list.boundingBox()).toEqual(before[0]);
  // Nothing says any more what the person was shown.
  await expect(another).toHaveCount(0);
  await context.setOffline(false);
  await expect(page.getByRole("main").getByRole("listitem")).toHaveCount(4);
  expect([await list.boundingBox(), await another.boundingBox()]).toEqual(before);
});

for (const first of ["refused", "held"] as const) {
  test(`a second return replaces the read under way, and what was on screen stays: ${first}`, async ({ page, context }) => {
    await page.setViewportSize({ width: 1280, height: 420 });
    await signIn(page, "one");
    await choose(page, "Déconnecter mes autres appareils");
    const message = page.getByRole("banner").getByRole("status");
    await expect(message).toHaveText("Vos autres appareils sont déconnectés.");
    await anotherSignsIn(context, "same-name");
    await mark(page);
    const scroller = page.locator('[data-side-menu] [data-slot="sidebar-content"]');
    await scroller.evaluate((element) => element.scrollTo(0, 60));
    const menu = await openAccount(page);
    const item = menu.getByRole("menuitem", { name: "Préférences" });
    await item.focus();

    let replaced = 0;
    const { open: release, opened } = gate();
    const reads = await readsOf(page, () => (replaced ? (replaced++, opened.then(() => "real" as const)) : first));
    expect(await comeBack(page, "focus")).toEqual([]);
    await watchNames(page);
    await expect.poll(() => reads.length).toBeGreaterThan(0);
    replaced = 1;
    expect(await comeBack(page, "pageshow")).toEqual([]);
    await expect.poll(() => replaced).toBeGreaterThan(1);
    const unchanged = async () => {
      expect(await same(page)).toBe(true);
      expect(page.url()).toBe(`${WEB}${at(COMPANY)}`);
      await expect(menu).toBeVisible();
      await expect(item).toBeFocused();
      await expect(message).toHaveText("Vos autres appareils sont déconnectés.");
      expect(await scroller.evaluate((element) => element.scrollTop)).toBe(60);
    };
    await unchanged();
    expect(await held(page, [...FIRST, SECOND])).toEqual([]);
    release();
    await expect(menuCompany(page)).toHaveText(SECOND);
    await unchanged();
    await noneSeen(page);
  });
}

// An answer that holds the first person's names is on its way when the tab is returned to.
for (const [asker, on] of [
  ["a return", "/account/companies"],
  ["a return", "/"],
  ["« Réessayer »", "/account/companies"],
  ["an account action", "/account/companies"],
] as const) {
  test(`names read before the return are never shown, asked by ${asker} on ${on}`, async ({ page, context }) => {
    await page.setViewportSize({ width: 1280, height: 800 });
    await signIn(page, personOn(on));
    // Both pages that show names are in the document, one of them kept hidden.
    await visitCompanies(page);
    if (on === "/") await home(page);
    if (asker === "« Réessayer »") {
      await setStub({ available: false });
      await page.reload();
      await expect(page.getByRole("button", { name: "Réessayer" })).toBeVisible();
      await page.waitForLoadState("networkidle");
      await setStub();
    }
    if (asker === "an account action") await page.route("**/bff/identity/me/sessions/others", (route) => route.fulfill({ status: 401, json: {} }));
    // The first answer is made for the first person, then kept from the browser; the fresh one is held after it.
    const [former, fresh] = [gate(), gate()];
    let read = 0;
    let given = false;
    await page.route(
      (url) => url.origin === WEB,
      async (route) => {
        if (!route.request().headers()["x-page-read"]) return route.fallback();
        if (read++ > 0) {
          await fresh.opened;
          return route.fallback().catch(() => {});
        }
        const response = await route.fetch();
        expect(await response.text()).toContain(FIRST[0]);
        await former.opened;
        await route.fulfill({ response }).catch(() => {});
        given = true;
      },
    );
    if (asker === "a return") await comeBack(page, "focus");
    if (asker === "« Réessayer »") await page.getByRole("button", { name: "Réessayer" }).click();
    if (asker === "an account action") await choose(page, "Déconnecter mes autres appareils");
    await expect.poll(() => read).toBe(1);
    await anotherSignsIn(context, "same-name");

    expect(await comeBack(page, "focus")).toEqual([]);
    await watchNames(page);
    await expect.poll(() => read).toBeGreaterThan(1);
    former.open();
    await expect.poll(() => given).toBe(true);
    // Time for the router to take it, had it been given to it.
    await page.waitForTimeout(300);
    expect(await held(page, [...FIRST, SECOND])).toEqual([]);
    fresh.open();
    await expect(menuCompany(page)).toHaveText(SECOND);
    await noneSeen(page);
  });
}

for (const on of ["/account/companies", "/"]) {
  test(`names whose layout comes first wait for their own read, on ${on}`, async ({ page, context }) => {
    await page.setViewportSize({ width: 1280, height: 800 });
    await signIn(page, personOn(on));
    await visitCompanies(page);
    if (on === "/") await home(page);
    await anotherSignsIn(context, "same-name");
    // The page's data begins at once, and the workspaces come after.
    await setStub({ person: "same-name", delayMs: 1500 });
    const answered = page.waitForResponse((response) => !!response.request().headers()["x-page-read"]);
    expect(await comeBack(page, "focus")).toEqual([]);
    await watchNames(page);
    await answered;
    expect(await held(page, [...FIRST, SECOND])).toEqual([]);
    // From « / », the new person's company is opened, and its page is read in turn.
    await expect(menuCompany(page)).toHaveText(SECOND, { timeout: 15_000 });
    await noneSeen(page);
  });
}

for (const how of ["told by its event", "that nothing told"] as const) {
  test(`a return made before the page's code has run, ${how}: the names the page came with are never shown`, async ({ page, context }) => {
    await page.setViewportSize({ width: 1280, height: 800 });
    await signIn(page, "one");
    const { open: release, opened } = gate();
    await page.route("**/_next/static/**/*.js*", async (route) => {
      await opened;
      await route.continue().catch(() => {});
    });
    await page.goto("/", { waitUntil: "commit" });
    await expect(title(page)).toHaveText("Accueil");
    await watchNames(page);
    expect(await held(page)).toEqual([]);
    await anotherSignsIn(context, "same-name");
    if (how === "told by its event") expect(await comeBack(page, "focus")).toEqual([]);
    release();
    await expect(menuCompany(page)).toHaveText(SECOND);
    await noneSeen(page);
  });
}

for (const [person, heading, path] of [["one", "Vue d'ensemble", at(COMPANY)], ["two-companies", "Accueil", "/"], ["none", NO_COMPANY, "/"], [undefined, "Bienvenue", "/"]] as const) {
  test(`a page is read once when it opens, and once for a return: ${person ?? "signed out"}`, async ({ page }) => {
    if (person) await signIn(page, person);
    const reads = await readsOf(page, () => "real");
    // Past the longest wait between two tries.
    const settledAt = async (count: number) => {
      await expect.poll(() => reads.length).toBe(count);
      await page.waitForTimeout(3500);
      expect(reads).toHaveLength(count);
      await expect(title(page)).toHaveText(heading);
    };
    await page.goto(path);
    await settledAt(1);
    await comeBack(page, "focus");
    await settledAt(2);
  });
}

test("a return is seen on the page of a person without a company, and after each change of person", async ({ page, context }) => {
  await signIn(page, "none");
  await expect(title(page)).toHaveText(NO_COMPANY);
  await mark(page);
  for (const person of ["one", "none", "same-name"]) {
    const tab = await anotherSignsIn(context, person);
    await tab.close();
    await comeBack(page, "focus");
    if (person === "none") {
      // On the former person's company, which says nothing of it; then on « / ».
      await expect(title(page)).toHaveText("Cette page n'existe pas, ou vous n'y avez pas accès");
      expect(await held(page)).toEqual([]);
      await home(page);
      await expect(title(page)).toHaveText(NO_COMPANY);
      expect(await held(page)).toEqual([]);
    } else await expectCompany(page, person === "one" ? FIRST[0] : SECOND);
  }
  expect(await same(page)).toBe(true);
});

for (const how of RETURNS) {
  test(`a return is seen on the signed-out page: ${how}`, async ({ page, context }) => {
    await page.goto("/");
    await expect(title(page)).toHaveText("Bienvenue");
    await page.waitForLoadState("networkidle");
    await mark(page);
    const tab = await context.newPage();
    await signIn(tab, "one");
    await comeBack(page, how);
    await expectCompany(page, FIRST[0]);
    await choose(tab, "Se déconnecter");
    await expect(state(tab, "signed-out")).toBeVisible();
    expect(await comeBack(page, how)).toEqual([]);
    await expect(title(page)).toHaveText("Bienvenue");
    // Again, now that a return has taken the product's layout away.
    await signIn(tab, "same-name");
    await comeBack(page, how);
    await expectCompany(page, SECOND, { whole: true });
    expect(await same(page)).toBe(true);
  });
}

for (const read of ["real", "held"] as const) {
  test(`a return loses nothing of a sign-in being asked, its page's read ${read === "held" ? "waiting" : "answered"}`, async ({ page }) => {
    await page.goto("/");
    await expect(title(page)).toHaveText("Bienvenue");
    await page.waitForLoadState("networkidle");
    const { open: release, opened } = gate();
    await page.route("**/bff/sign-in", async (route) => (await opened, route.fulfill({ status: 503, body: "" })));
    const reads = await readsOf(page, () => read);
    const button = page.getByRole("button", { name: "Se connecter" });
    await button.focus();
    await page.keyboard.press("Enter");
    await expect(button).toHaveAttribute("aria-busy", "true");
    await comeBack(page, "focus");
    await expect.poll(() => reads.length).toBeGreaterThan(0);
    await expect(button).toHaveAttribute("aria-busy", "true");
    await expect(button).toBeFocused();
    release();
    const message = page.getByText("La connexion n'a pas pu commencer. Réessayez dans un instant.");
    await expect(message).toBeVisible();
    await comeBack(page, "focus");
    await expect.poll(() => reads.length).toBeGreaterThan(1);
    await expect(message).toBeVisible();
    await expect(button).toHaveAttribute("aria-busy", "false");
    await expect(button).toBeFocused();
  });
}

test("a return loses nothing of an account action under way for a person without a company", async ({ page }) => {
  await signIn(page, "none");
  const { open: release, opened } = gate();
  await page.route("**/bff/identity/me/sessions/others", async (route) => (await opened, route.continue()));
  await choose(page, "Déconnecter mes autres appareils");
  await expect(accountButton(page)).toBeFocused();
  const reads = await readsOf(page, () => "real");
  await comeBack(page, "focus");
  await expect.poll(() => reads.length).toBe(1);
  await expect(accountButton(page)).toHaveAttribute("aria-busy", "true");
  release();
  const message = page.getByRole("banner").getByRole("status");
  await expect(message).toHaveText("Vos autres appareils sont déconnectés.");
  await comeBack(page, "focus");
  await expect.poll(() => reads.length).toBe(2);
  await page.waitForLoadState("networkidle");
  await expect(message).toHaveText("Vos autres appareils sont déconnectés.");
  await expect(accountButton(page)).toBeFocused();
});

for (const [kind, on] of [["refused", "/account/companies"], ["gateway", "/"], ["held", "/account/companies"], ["held", "/"]] as const) {
  test(`after signing out, the names leave even when the page read again does not come: ${kind}, on ${on}`, async ({ page }) => {
    await page.setViewportSize({ width: 1280, height: 800 });
    await signIn(page, personOn(on));
    await visitCompanies(page);
    if (on === "/") await home(page);
    let failing = true;
    const { open: release, opened } = gate();
    const reads = await readsOf(page, async () => {
      if (!failing) return "real";
      if (kind !== "held") return kind;
      await opened;
      return "real";
    });
    await fetch(`${STUB}/__stub/state`, { method: "POST", body: JSON.stringify({ identityAvailable: false }) });
    // From the first image that shows the answer to the end.
    await watchNames(page, FIRST, 'document.querySelector("header [role=status]").textContent.includes("Vous êtes déconnecté")');
    await choose(page, "Se déconnecter");
    const message = page.getByRole("banner").getByRole("status");
    await expect(message).toContainText("Vous êtes déconnecté sur cet appareil");
    await expect.poll(() => reads.length).toBeGreaterThan(0);
    expect(await held(page)).toEqual([]);
    await expect(state(page, "signed-in")).toBeVisible();
    failing = false;
    release();
    await expect(state(page, "signed-out")).toBeVisible({ timeout: 10_000 });
    await expect(page.getByRole("navigation")).toHaveCount(0);
    await expect(message).toContainText("Vous êtes déconnecté sur cet appareil");
    await noneSeen(page);
    expect(await held(page)).toEqual([]);
  });
}

test("on `/`, a company's link keeps the focus through a return", async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await signIn(page, "two-companies");
  const ways = page.getByRole("main").getByRole("listitem").getByRole("link");
  await expect(ways).toHaveCount(2);
  await ways.nth(1).focus();
  const { open: release, opened } = gate();
  await readsOf(page, () => opened.then(() => "real" as const));
  await comeBack(page, "focus");
  await expect(ways).toHaveCount(0);
  release();
  await expect(ways.nth(1)).toBeFocused();
});

for (const { size, viewport } of VIEWPORTS) {
  for (const how of RETURNS) {
    test(`on « / », ${how}, ${size}: the former names leave at once, nothing moves, and only the new person's company opens`, async ({ page, context }) => {
      await page.setViewportSize(viewport);
      await signIn(page, "two-companies");
      const names = [...FIRST, "Kouadio BTP"];
      await expect(page.getByRole("main").getByRole("listitem")).toHaveCount(2);
      await mark(page);
      await anotherSignsIn(context, "port");
      expect(await held(page, names)).not.toEqual([]);
      const { open: release, opened } = gate();
      const reads = await readsOf(page, () => opened.then(() => "real" as const));
      const before = await places(page);
      expect(await comeBack(page, how, names)).toEqual([]);
      await expect.poll(() => reads.length).toBeGreaterThan(0);
      expect(await held(page, names)).toEqual([]);
      expect(await places(page)).toEqual(before);
      await expect(page).toHaveURL("/");
      release();
      await expect(page).toHaveURL(at(COMPANY, "port"));
      await expectCompany(page, "Société du Port", { whole: true });
      expect(await held(page, names)).toEqual([]);
      expect(await same(page)).toBe(true);
    });
  }
}

test("a company's link keeps the focus through a return, and another person's list takes none", async ({ page, context }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await signIn(page, "two-companies");
  await visitCompanies(page);
  // The menu that was closed gives the focus back to its button, a moment later.
  await expect(companyButton(page)).toBeFocused();
  const ways = page.getByRole("main").getByRole("listitem").getByRole("link");
  await expect(ways).toHaveCount(3);
  await ways.nth(2).focus();
  const { open: release, opened } = gate();
  await readsOf(page, () => opened.then(() => "real" as const));
  await comeBack(page, "focus");
  await expect(ways).toHaveCount(0);
  release();
  await expect(ways.nth(2)).toBeFocused();
  await anotherSignsIn(context, "same-name");
  await comeBack(page, "focus");
  await expect(ways).toHaveText([SECOND]);
  await expect(ways).not.toBeFocused();
});

test("an entry opens while the page's read waits, and while an account action's answer is held", async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await signIn(page, "one");
  const press = async (label: string) => {
    await page.getByRole("link", { name: label, exact: true }).click();
    await expect(title(page)).toHaveText(label);
  };
  // The read that waits never gets an answer.
  const reads = await readsOf(page, (index) => (index === 0 ? "held" : "real"));
  await comeBack(page, "focus");
  await expect.poll(() => reads.length).toBe(1);
  await press("Chantiers");
  await page.unrouteAll({ behavior: "ignoreErrors" });
  await comeBack(page, "focus");
  await expect(menuCompany(page)).toContainText(FIRST[0]);

  const { open: release, opened } = gate();
  await page.route("**/bff/identity/me/sessions/others", async (route) => (await opened, route.continue()));
  await choose(page, "Déconnecter mes autres appareils");
  await expect(accountButton(page)).toHaveAttribute("aria-busy", "true");
  await press("Documents");
  await expect(menuCompany(page)).toContainText(FIRST[0]);
  await expect(accountButton(page)).toHaveAttribute("aria-busy", "true");
  release();
  await expect(page.getByRole("banner").getByRole("status")).toHaveText("Vos autres appareils sont déconnectés.");
  await expect(accountButton(page)).toHaveAttribute("aria-busy", "false");
});

test("going back opens the former page while the read of the present one waits", async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await signIn(page, "one");
  await visit(page, at(SITES));
  const reads = await readsOf(page, (index) => (index === 0 ? "held" : "real"));
  await comeBack(page, "focus");
  await expect.poll(() => reads.length).toBe(1);
  await page.goBack();
  await expect(title(page)).toHaveText("Vue d'ensemble");
  await expect(menuCompany(page)).toContainText(FIRST[0]);
});

test("signing out is possible while a later read waits, whatever an earlier action was answered", async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await signIn(page, "one");
  await page.route("**/bff/identity/me/sessions/others", (route) => route.fulfill({ status: 401, json: {} }));
  await choose(page, "Déconnecter mes autres appareils");
  await expect(page.getByRole("banner").getByRole("status")).toContainText("n'ont pas pu être déconnectés");
  await expect(menuCompany(page)).toContainText(FIRST[0]);
  const reads = await readsOf(page, (index) => (index === 0 ? "held" : "real"));
  await comeBack(page, "focus");
  await expect.poll(() => reads.length).toBe(1);
  await expect(accountButton(page)).toHaveAttribute("aria-busy", "false");
  await choose(page, "Se déconnecter");
  await expect(state(page, "signed-out")).toBeVisible();
});

test("what an action answered leaves with the page where it was asked", async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await signIn(page, "one");
  await choose(page, "Déconnecter mes autres appareils");
  const message = page.getByRole("banner").getByRole("status");
  await expect(message).toHaveText("Vos autres appareils sont déconnectés.");
  await visit(page, at(SITES));
  await expect(title(page)).toHaveText("Chantiers");
  await expect(message).toHaveText("");
});

test("the browser's own history restores a page that is already without the names", async ({ baseURL }) => {
  // Playwright turns the back-forward cache off by a flag: here it is on.
  const browser = await chromium.launch({ channel: "chromium", ignoreDefaultArgs: ["--disable-back-forward-cache"] });
  try {
    const context = await browser.newContext({ baseURL, viewport: { width: 1280, height: 800 }, locale: "fr-FR", extraHTTPHeaders: fromEdge(test.info().testId) });
    const page = await context.newPage();
    // Chromium does not keep a `no-store` page of this kind: this test alone takes that header off the document.
    await context.route(`${WEB}${at(COMPANY)}`, async (route) => {
      if (!route.request().isNavigationRequest()) return route.fallback();
      const response = await route.fetch({ maxRedirects: 0 });
      await route.fulfill({ response, headers: { ...response.headers(), "cache-control": "private, max-age=0" } });
    });
    await signIn(page, "one");
    await page.reload();
    await expect(menuCompany(page)).toContainText(FIRST[0]);
    await page.waitForLoadState("networkidle");
    await context.unrouteAll({ behavior: "ignoreErrors" });

    await page.evaluate(
      ([names, find]) => {
        const holds = new Function(`return (${find})`)() as (names: string[]) => string[];
        const kept = window as unknown as { __restored?: { persisted: boolean; names: string[] } };
        // Before the application's own listener, on the way down.
        window.addEventListener("pageshow", (event) => (kept.__restored = { persisted: event.persisted, names: holds(names as string[]) }), { capture: true });
      },
      [FIRST, namesHeld.toString()] as const,
    );
    const menu = await openAccount(page);
    const item = menu.getByRole("menuitem", { name: "Préférences" });
    await item.focus();
    await anotherSignsIn(context, "same-name");
    // The companies come late: what is shown before them can be seen.
    await setStub({ person: "same-name", delayMs: 2000 });
    await page.goto(`${STUB}/__stub/person-requests`);

    // Playwright loses hold of a page that the history restores: a session of the browser's own protocol reads it.
    const session = await context.newCDPSession(page);
    const ask = async <T>(expression: string) => (await session.send("Runtime.evaluate", { expression, returnByValue: true })).result.value as T;
    const names = () => ask<string[]>(`(${namesHeld.toString()})(${JSON.stringify(FIRST)})`);
    const kept = () => ask<string>(`[document.querySelectorAll('[role="menu"][data-open]').length, document.activeElement.textContent].join(" ")`);
    await ask("history.back()");
    await expect.poll(() => ask<string>("location.origin")).toBe(WEB);
    const why = await ask<string>('JSON.stringify(performance.getEntriesByType("navigation")[0].notRestoredReasons ?? null)');
    expect(await ask<object>("window.__restored"), `kept by the history: ${why}`).toEqual({ persisted: true, names: [] });
    expect([await names(), await kept()]).toEqual([[], "1 Préférences"]);
    await expect.poll(() => ask<string>('document.querySelector("[data-side-menu] [data-menu-company]")?.textContent ?? ""')).toBe(SECOND);
    expect([await names(), await kept()]).toEqual([[], "1 Préférences"]);
  } finally {
    await browser.close();
  }
});
