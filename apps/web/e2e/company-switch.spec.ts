import { expect, type Locator, type Page } from "@playwright/test";

import { addressOf, COMPANY } from "../src/lib/company-address";
import { FOUNDING_PATH } from "../src/lib/founding-page";
import { companyOf } from "../tests/support/fake-identifiers.mjs";
import { at, axeDefects, closeMenu, companyButton, companyInitials, companyPanel, foundByCall, menuButton, menuCompany, openCompany, openMenu, push, ruleDefects, state } from "./checks";
import { clippedText, focusIndicatorRatio, horizontalOverflow, settled, targetSizes } from "./rules";
import { test } from "./test";

// The company's place, the panel that it opens, and the company in the site header (ADR-ARCH-098 sections 2 and 4).
const STUB = "http://127.0.0.1:4010";
const SITES = `${COMPANY}/sites`;
const PHONE = { width: 390, height: 844 };
const DESKTOP = { width: 1280, height: 800 };
const SIZES = [["phone", PHONE], ["desktop", DESKTOP]] as const;
const LAST = ["Mes entreprises", "Créer une autre entreprise"];
const NONE_FOUND = "Aucune entreprise trouvée.";

async function setStub(data: { person?: string; delayMs?: number; available?: boolean; organizationAvailable?: boolean } = {}) {
  expect((await fetch(`${STUB}/__stub/state`, { method: "POST", body: JSON.stringify(data) })).status).toBe(204);
}
test.beforeEach(() => setStub());
test.afterEach(() => setStub());

async function signIn(page: Page, person: string, path?: string) {
  await setStub({ person });
  await page.goto("/");
  await page.getByRole("button", { name: "Se connecter" }).click();
  await expect(state(page, "signed-in")).toBeVisible();
  await page.waitForLoadState("networkidle");
  if (path) {
    await page.goto(path);
    await page.waitForLoadState("networkidle");
  }
}

const title = (page: Page) => page.getByRole("heading", { level: 1 });
const search = (page: Page) => companyPanel(page).getByRole("searchbox", { name: "Rechercher une entreprise" });
const entries = (page: Page) => companyPanel(page).getByRole("group", { name: "Entreprises" }).getByRole("menuitem");
const said = (page: Page) => companyPanel(page).getByRole("status");
const last = (page: Page, name: string) => companyPanel(page).getByRole("menuitem", { name, exact: true });
const inHeader = (page: Page) => page.locator("[data-header-company]");
const highlighted = (page: Page) => companyPanel(page).locator("[data-highlighted]");
const topOf = async (locator: Locator) => (await locator.boundingBox())!.y;

for (const [size, viewport] of SIZES) {
  test.describe(size, () => {
    test.use({ viewport });

    for (const [person, count, searched] of [["one", 1, false], ["three", 3, false], ["six", 6, false], ["seven", 7, true], ["twenty", 20, true]] as const) {
      test(`the panel meets the rules, with the present company first told: ${person}`, { tag: "@dark" }, async ({ page }, { project }) => {
        await signIn(page, person, at(COMPANY, person));
        await openMenu(page);
        await page.screenshot({ path: `test-results/screens/${project.name}-${size}-company-${person}-closed.png` });
        await openCompany(page);
        await page.mouse.move(0, 0);
        await page.screenshot({ path: `test-results/screens/${project.name}-${size}-company-${person}-open.png` });
        await expect(entries(page)).toHaveCount(count);
        await expect(search(page)).toHaveCount(searched ? 1 : 0);
        if (searched) await expect(search(page)).toBeFocused();
        await expect(companyPanel(page).getByRole("menuitem").filter({ hasNot: page.locator("[data-company-initials]") })).toHaveText(LAST);
        // One is the present one, for the eye and for a screen reader.
        await expect(companyPanel(page).locator('[aria-current="true"]')).toHaveCount(1);
        await expect(entries(page).first()).toHaveAttribute("aria-current", "true");
        await expect(entries(page).first().locator("svg")).toBeVisible();
        for (const name of LAST) await expect(last(page, name)).toBeInViewport({ ratio: 1 });
        expect(await ruleDefects(page)).toEqual([]);
        // axe cannot decide the contrast of an entry that the edge of the list cuts: with seven companies it has them all.
        if (count <= 8) expect(await axeDefects(page, "[data-company-panel]")).toEqual({ violations: [], undecidedContrast: [] });

        const [panel, place] = [(await companyPanel(page).boundingBox())!, (await companyButton(page).boundingBox())!];
        if (size === "desktop") {
          expect([panel.x, panel.width]).toEqual([place.x, 300]);
          expect(panel.y).toBeGreaterThanOrEqual(place.y + place.height);
        } else expect([panel.x, panel.width, panel.y + panel.height]).toEqual([8, PHONE.width - 16, PHONE.height - 8]);
        const height = (await entries(page).first().boundingBox())!.height;
        expect(height).toBeGreaterThanOrEqual(size === "phone" ? 48 : 40);
        // Eight at once, the others by scrolling.
        const list = companyPanel(page).locator("[data-companies]");
        expect(await list.evaluate((element) => element.scrollHeight > element.clientHeight)).toBe(count > 8);
        if (count > 8) expect((await list.boundingBox())!.height).toBe(8 * height);
      });
    }

    test("the keyboard is seen on each entry, without a search", { tag: "@dark" }, async ({ page }) => {
      await signIn(page, "three", at(SITES, "three"));
      await openMenu(page);
      await companyButton(page).focus();
      await page.keyboard.press("Enter");
      await expect(companyPanel(page)).toBeVisible();
      for (const entry of await companyPanel(page).getByRole("menuitem").all()) {
        await expect(entry).toBeFocused();
        const { ratio, detail } = await focusIndicatorRatio(entry);
        expect(ratio, detail).toBeGreaterThanOrEqual(3);
        await page.keyboard.press("ArrowDown");
      }
      await page.keyboard.press("Escape");
      await expect(companyPanel(page)).toHaveCount(0);
      await expect(companyButton(page)).toBeFocused();
    });

    test("the keyboard is seen in the search, and on the entry that the arrows reach", { tag: "@dark" }, async ({ page }, { project }) => {
      await signIn(page, "seven", at(SITES, "seven"));
      await openMenu(page);
      await companyButton(page).focus();
      await page.keyboard.press("Enter");
      await expect(search(page)).toBeFocused();
      const { ratio, detail } = await focusIndicatorRatio(search(page).locator(".."));
      expect(ratio, detail).toBeGreaterThanOrEqual(3);
      // Opened by the keyboard, it is on the first entry already.
      for (let index = 0; index < 9; index++) {
        if (index) await page.keyboard.press("ArrowDown");
        await expect(highlighted(page)).toHaveCount(1);
        await expect(companyPanel(page).getByRole("menuitem").nth(index)).toHaveAttribute("data-highlighted", "");
        await expect(highlighted(page)).toBeInViewport();
        await expect(highlighted(page)).not.toHaveCSS("box-shadow", "none");
        await expect(search(page)).toBeFocused();
      }
      await page.screenshot({ path: `test-results/screens/${project.name}-${size}-company-search-keyboard.png` });
    });

    test("the search finds a company whatever the case and the accents, and says when there is none", { tag: "@dark" }, async ({ page }, { project }) => {
      await signIn(page, "twenty", at(SITES, "twenty"));
      await openCompany(page);
      await expect(said(page)).toHaveText("20 entreprises");
      await expect(search(page)).toHaveAccessibleDescription("20 entreprises");
      for (const [asked, found] of [["ETANCHEITE", "Étanchéité du Littoral"], ["façades", "Façades de l'Ouest"], ["facades de l’o", "Façades de l'Ouest"]]) {
        await search(page).fill(asked);
        await expect(entries(page)).toHaveText([new RegExp(found)]);
        await expect(said(page)).toHaveText("1 entreprise trouvée");
      }
      await search(page).fill("generale 1");
      await expect(said(page)).toHaveText("10 entreprises trouvées");
      await search(page).fill("");
      await expect(said(page)).toHaveText("20 entreprises");

      await search(page).fill("aucune de ce nom");
      await expect(entries(page)).toHaveCount(0);
      await expect(said(page)).toHaveText(NONE_FOUND);
      await expect(said(page)).toBeInViewport({ ratio: 1 });
      for (const name of LAST) await expect(last(page, name)).toBeVisible();
      await settled(page);
      await page.screenshot({ path: `test-results/screens/${project.name}-${size}-company-search-none.png` });
      expect(await axeDefects(page, "[data-company-panel]")).toEqual({ violations: [], undecidedContrast: [] });
      const url = page.url();
      await page.keyboard.press("Enter");
      await settled(page);
      await expect(companyPanel(page)).toBeVisible();
      expect(page.url()).toBe(url);

      // Chosen by Enter alone, from the search; what was typed is not there the next time.
      await search(page).fill("lagune");
      await expect(entries(page)).toHaveCount(1);
      await page.keyboard.press("Enter");
      await expect(page).toHaveURL(at(SITES, "twenty", 2));
      await expect(companyPanel(page)).toHaveCount(0);
      await openCompany(page);
      await expect(search(page)).toHaveValue("");
      await expect(entries(page)).toHaveCount(20);
    });

    test("a change of company opens the same page of the other, and moves no other window", async ({ page, context }) => {
      await signIn(page, "two-companies", `${at(SITES, "two-companies")}?state=open`);
      const other = await context.newPage();
      await other.goto(at(SITES, "two-companies"));
      await other.waitForLoadState("networkidle");
      const acts: [string, () => Promise<void>][] = [
        ["the mouse", async () => { await openCompany(page); await entries(page).nth(1).click(); }],
        ["the keyboard", async () => {
          await openMenu(page);
          await companyButton(page).focus();
          await page.keyboard.press("Enter");
          await expect(companyPanel(page)).toBeVisible();
          await page.keyboard.press("Home");
          await page.keyboard.press("ArrowDown");
          await expect(entries(page).nth(1)).toBeFocused();
          await page.keyboard.press("Enter");
        }],
      ];
      for (const [name, act] of acts) {
        await page.goto(`${at(SITES, "two-companies")}?state=open`);
        await page.waitForLoadState("networkidle");
        await act();
        await expect(page, name).toHaveURL(at(SITES, "two-companies", 2));
        await expect(title(page)).toHaveText("Chantiers");
        // The phone's menu goes with the choice.
        if (size === "phone") await expect(page.getByRole("dialog")).toHaveCount(0);
        await openMenu(page);
        await expect(companyPanel(page)).toHaveCount(0);
        await openCompany(page);
        await expect(entries(page).nth(1)).toHaveAttribute("aria-current", "true");
        await page.keyboard.press("Escape");
        await closeMenu(page);
      }
      expect(other.url()).toBe(new URL(at(SITES, "two-companies"), page.url()).href);

      // An ordinary link: with the key for it, another tab opens, and this one stays.
      await openCompany(page);
      const [tab] = await Promise.all([context.waitForEvent("page"), entries(page).first().click({ modifiers: ["ControlOrMeta"] })]);
      await expect(tab).toHaveURL(at(SITES, "two-companies"));
      await expect(page).toHaveURL(at(SITES, "two-companies", 2));
    });

    test("from a page of the person, a change opens the company's own page", async ({ page }) => {
      await signIn(page, "two-companies");
      for (const path of ["/inbox", "/account/companies"]) {
        await page.goto(path);
        await page.waitForLoadState("networkidle");
        await openMenu(page);
        await expect(companyButton(page)).toHaveText(/Mes entreprises/);
        await openCompany(page);
        await expect(companyPanel(page).locator('[aria-current="true"]')).toHaveCount(0);
        await entries(page).nth(1).click();
        await expect(page).toHaveURL(at(COMPANY, "two-companies", 2));
      }
    });

    for (const [person, apart] of [
      ["alike", ["Chantier Nord", ...[1, 2].map((index) => `Réf. ${companyOf("alike", index).slice(-8)}`)]],
      ["alike-ends", [0, 1].map((index) => `Réf. ${companyOf("alike-ends", index)}`)],
      ["alike-long", ["première", "deuxième"].map((which) => `Réhabilitation du groupe scolaire de la rive sud et de ses abords, ${which} tranche`)],
    ] as [string, string[]][]) {
      test(`companies of one name are told apart wherever they are named: ${person}`, { tag: "@dark" }, async ({ page }, { project }) => {
        await signIn(page, person);
        const whole = async (where: Locator, text: string) => {
          await expect(where).toBeVisible();
          await expect(where).toContainText(text);
          expect(await clippedText(page)).toEqual([]);
          expect(await horizontalOverflow(page)).toEqual([]);
        };
        // The lists of « / » and of « Mes entreprises ».
        for (const path of ["/", "/account/companies"]) {
          await page.goto(path);
          await page.waitForLoadState("networkidle");
          for (const [index, text] of apart.entries()) await whole(page.locator("main li").nth(index), text);
          // Each link alone says which company it opens.
          for (const [index, text] of apart.entries()) await expect(page.locator("main li").nth(index).getByRole("link")).toHaveAccessibleName(new RegExp(`^(Ouvrir )?Kouassi BTP .*${text}`));
        }
        for (const [index, text] of apart.entries()) {
          await page.goto(at(`${COMPANY}/safety/audits`, person, index));
          await page.waitForLoadState("networkidle");
          await whole(inHeader(page), text);
          await page.goto(at(COMPANY, person, index));
          await page.waitForLoadState("networkidle");
          await whole(inHeader(page), text);
          await page.screenshot({ path: `test-results/screens/${project.name}-${size}-company-${person}-${index}-header.png` });
          await openMenu(page);
          await whole(menuCompany(page), text);
          await openCompany(page);
          await expect(entries(page)).toHaveCount(apart.length);
          for (const [at, other] of apart.entries()) await whole(entries(page).nth(at), other);
          await page.screenshot({ path: `test-results/screens/${project.name}-${size}-company-${person}-${index}-open.png` });
        }
        expect(await ruleDefects(page)).toEqual([]);
      });
    }

    test("companies whose own names are not read have one name each in the lists", async ({ page }) => {
      await signIn(page, "alike-unread", "/account/companies");
      const rows = page.locator("main li");
      await expect(rows).toHaveText(["Chantier Nord", /^Chantier Nord\s*Espace de travail : Chantier Sud$/, "Chantier Sud"]);
      for (const [index, company] of [0, 0, 2].entries()) await expect(rows.nth(index).getByRole("link")).toHaveAttribute("href", at(COMPANY, "alike-unread", company));
    });

    test("the founding page tells companies of one name apart by their reference", async ({ page }) => {
      await signIn(page, "none");
      const ids = [await foundByCall(page, "Kouassi BTP"), await foundByCall(page, "Kouassi BTP")];
      await page.goto(FOUNDING_PATH);
      await expect(page.locator("main li")).toHaveCount(2);
      for (const id of ids) await expect(page.locator("main li").filter({ has: page.locator(`a[href$="${id}"]`) })).toHaveText(`Ouvrir Kouassi BTP Réf. ${id.slice(-8)}`);
      // The product seen beside it runs off the screen, as founding.spec.ts says.
      expect((await clippedText(page)).filter((defect) => /Kouassi|Réf/.test(defect))).toEqual([]);
    });

    test("the site header names the company of a person who has several, and no other", async ({ page }) => {
      await signIn(page, "one", at(SITES));
      await openMenu(page);
      await expect(menuCompany(page)).toBeVisible();
      await closeMenu(page);
      await expect(inHeader(page)).toHaveCount(0);
      const alone = await topOf(title(page));
      await signOutAnd(page, "three");
      await page.goto(at(SITES, "three", 1));
      await expect(inHeader(page)).toHaveText("Lagune Construction");
      const [label, heading] = [(await inHeader(page).boundingBox())!, (await title(page).boundingBox())!];
      if (size === "desktop") expect(label.x + label.width).toBeLessThan(heading.x);
      else {
        expect(label.x).toBe(heading.x);
        expect(label.y).toBeGreaterThan(heading.y);
      }
      expect(heading.y).toBe(alone);
      await page.goto("/inbox");
      await page.waitForLoadState("networkidle");
      await expect(inHeader(page)).toHaveCount(0);
    });

    test("a company that none of the person's workspaces gives is named by nothing", async ({ page }) => {
      await signIn(page, "owner");
      await page.goto(addressOf(`${COMPANY}/settings/members`, companyOf("owner", 9)));
      await page.waitForLoadState("networkidle");
      await expect(page.getByRole("banner")).toContainText("Entreprise non lue");
      await openMenu(page);
      await expect(companyButton(page)).toHaveText(/Mes entreprises/);
      await openCompany(page);
      await expect(companyPanel(page).locator('[aria-current="true"]')).toHaveCount(0);
    });

    test("workspaces that cannot be read name no company, and the two last entries still serve", { tag: "@dark" }, async ({ page }) => {
      await signIn(page, "three");
      await setStub({ person: "three", available: false });
      await page.goto(at(SITES, "three"));
      await expect(page.getByRole("banner")).toContainText("Entreprise non lue");
      await openMenu(page);
      await expect(companyInitials(page)).toHaveCount(0);
      await openCompany(page);
      await expect(said(page)).toHaveText("Vos entreprises n'ont pas pu être lues.");
      await expect(entries(page)).toHaveCount(0);
      expect(await axeDefects(page, "[data-company-panel]")).toEqual({ violations: [], undecidedContrast: [] });
      await last(page, LAST[0]).click();
      await expect(page).toHaveURL("/account/companies");
    });

    test("a change to a company that is no longer theirs gets the one answer of a hidden company", async ({ page, context }) => {
      await signIn(page, "two-companies", at(SITES, "two-companies"));
      await openCompany(page);
      await expect(entries(page)).toHaveCount(2);
      // Another person signs in elsewhere in this browser: this tab does not know it yet.
      const other = await context.newPage();
      await context.clearCookies();
      await signIn(other, "one");
      await entries(page).nth(1).click();
      await expect(page).toHaveURL(at(SITES, "two-companies", 2));
      const main = page.getByRole("main");
      await expect(main.getByRole("heading", { name: "Cette page n'existe pas, ou vous n'y avez pas accès" })).toBeVisible();
      // Nothing established that a role refuses it, and nobody is led elsewhere.
      await expect(page.locator("body")).not.toContainText("Votre rôle");
      await expect(main.getByRole("link", { name: "Revenir à l'accueil" })).toBeVisible();
    });

    test("another founding carries the companies that the panel shows, and only from this tab", async ({ page, context }) => {
      const openings: string[][] = [];
      context.on("request", (request) => void (request.url().endsWith("/bff/founding/opening") && openings.push((request.postDataJSON() as { shown: string[] }).shown)));
      await signIn(page, "twenty", at(SITES, "twenty"));
      const found = last(page, LAST[1]);
      await openCompany(page);
      await search(page).fill("lagune");
      await expect(entries(page)).toHaveCount(1);
      const [tab] = await Promise.all([context.waitForEvent("page"), found.click({ modifiers: ["ControlOrMeta"] })]);
      await expect.poll(() => openings).toEqual([[]]);
      await tab.close();
      // Nothing was left for a founding that this tab opens by another way.
      await push(page, FOUNDING_PATH);
      await expect.poll(() => openings).toEqual([[], []]);

      await page.goto(at(SITES, "twenty"));
      await page.waitForLoadState("networkidle");
      await openCompany(page);
      await search(page).fill("lagune");
      await expect(entries(page)).toHaveCount(1);
      await found.click();
      await expect(page).toHaveURL(FOUNDING_PATH);
      await expect.poll(() => openings).toEqual([[], [], [companyOf("twenty", 2)]]);
    });

    test("while the read waits, the page is there, the place without a name, and the two last entries serve", async ({ page }) => {
      await signIn(page, "alike");
      await setStub({ person: "alike", delayMs: 2500 });
      await page.goto(at(SITES, "alike"), { waitUntil: "commit" });
      await expect(title(page)).toHaveText("Chantiers");
      await openMenu(page);
      await expect(companyButton(page)).toHaveText(/Mes entreprises/);
      await expect(companyInitials(page)).toHaveCount(0);
      await openCompany(page);
      await expect(said(page)).toHaveText("Lecture en cours");
      for (const name of LAST) await expect(last(page, name)).toBeVisible();
      const places = async () => [await page.locator("[data-side-menu] [data-company-place]").filter({ visible: true }).boundingBox(), await page.locator("h1").filter({ visible: true }).boundingBox(), await page.locator("main p").filter({ hasText: "Tous les chantiers" }).filter({ visible: true }).first().boundingBox()];
      const before = await places();
      await expect(entries(page)).toHaveCount(3, { timeout: 10_000 });
      await expect(companyPanel(page)).toBeVisible();
      const after = await places();
      // On a desktop the title makes room for the company, which comes before it on the same line.
      const room = size === "desktop" ? (await inHeader(page).locator("..").boundingBox())!.width : 0;
      expect(after[1]!.x - before[1]!.x).toBeCloseTo(room, 0);
      expect([after[0], { ...after[1], x: 0 }, after[2]]).toEqual([before[0], { ...before[1], x: 0 }, before[2]]);

      // The two last entries answer while the read waits.
      for (const [name, url] of [[LAST[0], "/account/companies"], [LAST[1], FOUNDING_PATH]]) {
        await page.goto(at(SITES, "alike"), { waitUntil: "commit" });
        await openCompany(page);
        await expect(said(page)).toHaveText("Lecture en cours");
        await last(page, name).click();
        await expect(page).toHaveURL(url, { timeout: 15_000 });
      }
    });

    test("a label longer than its line moves the page by its other lines alone, and neither the title nor the place down", async ({ page }) => {
      await signIn(page, "alike-long");
      // Each frame of one opening of the page: what it holds just before the label, then with it.
      await page.addInitScript(() => {
        const seen = (selector: string, words = "") => Array.from(document.querySelectorAll(selector)).find((element) => element.checkVisibility() && element.textContent!.includes(words))?.getBoundingClientRect().y;
        const record = { before: {} as Record<string, number | undefined>, after: {} as Record<string, number | undefined>, shift: 0 };
        (window as unknown as { __record: typeof record }).__record = record;
        new PerformanceObserver((list) => {
          for (const entry of list.getEntries()) record.shift += (entry as unknown as { value: number }).value;
        }).observe({ type: "layout-shift", buffered: true });
        const frame = () => {
          const now = { title: seen("h1"), place: seen("[data-side-menu] [data-company-place]"), text: seen("main p", "Tous les chantiers") };
          record[seen("[data-header-company]") === undefined ? "before" : "after"] = now;
          requestAnimationFrame(frame);
        };
        requestAnimationFrame(frame);
      });
      await setStub({ person: "alike-long", delayMs: 1800 });
      await page.goto(at(SITES, "alike-long"), { waitUntil: "commit" });
      // On a phone the place is in the menu, which has to be open before the label comes.
      await openMenu(page);
      await expect(inHeader(page)).toContainText("première tranche", { timeout: 10_000 });
      await settled(page);
      const { before, after, shift } = await page.evaluate(() => (window as unknown as { __record: { before: Record<string, number>; after: Record<string, number>; shift: number } }).__record);
      expect(before.text).toBeGreaterThan(0);
      expect(before.place).toBeGreaterThan(0);
      expect([after.title, after.place]).toEqual([before.title, before.place]);
      expect(after.text - before.text).toBe(size === "desktop" ? 0 : 32);
      // The target of WEB-P9.
      expect(shift).toBeLessThan(0.1);
    });

    test("opened before the first read, the panel gets its search, and the focus stays in it", async ({ page }) => {
      await signIn(page, "twenty");
      await setStub({ person: "twenty", delayMs: 2500 });
      await page.goto(at(SITES, "twenty"), { waitUntil: "commit" });
      await openCompany(page);
      await expect(said(page)).toHaveText("Lecture en cours");
      await expect(search(page)).toHaveCount(0);
      await expect(search(page)).toBeFocused({ timeout: 10_000 });
      await expect(entries(page)).toHaveCount(20);
      await page.keyboard.press("Escape");
      await expect(companyPanel(page)).toHaveCount(0);
      await expect(companyButton(page)).toBeFocused();
    });
  });
}

/** Ends the session of this browser and signs `person` in. */
async function signOutAnd(page: Page, person: string) {
  await page.context().clearCookies();
  await signIn(page, person);
}

test.describe("with a finger", () => {
  test.use({ viewport: PHONE, hasTouch: true });

  test("a tap opens the panel on its search, and another changes the company", async ({ page }) => {
    await signIn(page, "seven", at(SITES, "seven"));
    await menuButton(page).tap();
    await expect(companyButton(page)).toBeVisible();
    await settled(page);
    await companyButton(page).tap();
    await expect(search(page)).toBeFocused();
    await settled(page);
    expect(await targetSizes(page)).toEqual([]);
    await entries(page).nth(3).tap();
    await expect(page).toHaveURL(at(SITES, "seven", 3));
  });

  test("with two companies, a tap changes the company on the same page, and moves no other window", async ({ page, context }) => {
    await signIn(page, "two-companies", at(SITES, "two-companies"));
    const other = await context.newPage();
    await other.goto(at(SITES, "two-companies"));
    await other.waitForLoadState("networkidle");
    await menuButton(page).tap();
    await settled(page);
    await companyButton(page).tap();
    await expect(entries(page)).toHaveCount(2);
    await expect(search(page)).toHaveCount(0);
    await settled(page);
    await entries(page).nth(1).tap();
    await expect(page).toHaveURL(at(SITES, "two-companies", 2));
    await expect(title(page)).toHaveText("Chantiers");
    expect(other.url()).toBe(new URL(at(SITES, "two-companies"), page.url()).href);
  });

  // The keyboard of a phone takes the bottom of what is seen, and not every browser makes the page smaller for it.
  test("the keyboard of a phone hides neither the search, nor a company, nor the two last entries", async ({ page }, { project }) => {
    const KEYBOARD = 420;
    await page.addInitScript((keyboard) => {
      const real = Object.getOwnPropertyDescriptor(VisualViewport.prototype, "height")!;
      const state = window as unknown as { __keyboard: boolean };
      Object.defineProperty(VisualViewport.prototype, "height", { get() { return (real.get!.call(this) as number) - (state.__keyboard ? keyboard : 0); } });
    }, KEYBOARD);
    await signIn(page, "seven", at(SITES, "seven"));
    await openCompany(page);
    await page.evaluate(() => {
      (window as unknown as { __keyboard: boolean }).__keyboard = true;
      window.visualViewport!.dispatchEvent(new Event("resize"));
    });
    const seen = { top: 0, bottom: PHONE.height - KEYBOARD };
    const isSeen = async (locator: Locator) => {
      const { y, height } = (await locator.boundingBox())!;
      return y >= seen.top && y + height <= seen.bottom;
    };
    await expect.poll(() => isSeen(companyPanel(page))).toBe(true);
    await expect(search(page)).toBeFocused();
    await page.screenshot({ path: `test-results/screens/${project.name}-phone-company-keyboard.png` });
    for (const one of [search(page), entries(page).first(), ...LAST.map((name) => last(page, name))]) expect(await isSeen(one)).toBe(true);
    for (const entry of await entries(page).all()) {
      await entry.scrollIntoViewIfNeeded();
      expect(await isSeen(entry)).toBe(true);
      await expect(entry).toBeInViewport({ ratio: 0.99 });
    }
    await search(page).fill("aucune de ce nom");
    await expect(said(page)).toHaveText(NONE_FOUND);
    expect(await isSeen(said(page))).toBe(true);
    await page.keyboard.press("Enter");
    await expect(page).toHaveURL(at(SITES, "seven"));
    await last(page, LAST[1]).tap();
    await expect(page).toHaveURL(FOUNDING_PATH);

    await page.goto(at(SITES, "seven"));
    await page.waitForLoadState("networkidle");
    await openCompany(page);
    await page.evaluate(() => {
      (window as unknown as { __keyboard: boolean }).__keyboard = true;
      window.visualViewport!.dispatchEvent(new Event("resize"));
    });
    await expect.poll(() => isSeen(companyPanel(page))).toBe(true);
    await last(page, LAST[0]).tap();
    await expect(page).toHaveURL("/account/companies");
  });
});

test("folded to its icons, the menu keeps the square alone, which opens the same panel", { tag: "@dark" }, async ({ page }, { project }) => {
  await page.setViewportSize(DESKTOP);
  await signIn(page, "three", at(SITES, "three"));
  await menuButton(page).click();
  await expect(page.locator('[data-slot="sidebar"][data-collapsible="icon"]')).toHaveCount(1);
  await page.mouse.move(700, 500);
  await settled(page);
  const [square, place] = await Promise.all([companyInitials(page).locator("..").boundingBox(), companyButton(page).boundingBox()]);
  expect([square!.width, square!.height]).toEqual([30, 30]);
  expect(square!.x + square!.width / 2).toBe(place!.x + place!.width / 2);
  await expect(companyButton(page)).toHaveCSS("border-top-color", "rgba(0, 0, 0, 0)");
  await openCompany(page);
  await expect(entries(page)).toHaveCount(3);
  expect((await companyPanel(page).boundingBox())!.width).toBe(300);
  await page.screenshot({ path: `test-results/screens/${project.name}-desktop-company-three-folded.png` });
  await entries(page).nth(1).click();
  await expect(page).toHaveURL(at(SITES, "three", 1));
});

test("folded to its icons, the button still says the company, and what tells it from another", async ({ page }) => {
  await page.setViewportSize(DESKTOP);
  await signIn(page, "alike", at(SITES, "alike", 1));
  await menuButton(page).click();
  await expect(page.locator('[data-slot="sidebar"][data-collapsible="icon"]')).toHaveCount(1);
  const marks = ["Chantier Nord", ...[1, 2].map((index) => `Réf. ${companyOf("alike", index).slice(-8)}`)];
  await expect(companyButton(page)).toHaveAccessibleName(`Entreprise Kouassi BTP ${marks[1]}`);
  await expect(inHeader(page)).toContainText(marks[1]);
  await openCompany(page);
  for (const [index, mark] of marks.entries()) await expect(entries(page).nth(index)).toContainText(mark);
  expect(await clippedText(page)).toEqual([]);
  await page.keyboard.press("Escape");
  await page.goto("/inbox");
  await expect(companyButton(page)).toHaveAccessibleName("Mes entreprises");
});

test("a search that could not be loaded is asked for again when the panel opens", async ({ page }) => {
  await page.setViewportSize(DESKTOP);
  let refused = 0;
  await page.route("**/_next/static/**/*.js", async (route) => {
    const response = await route.fetch();
    const holdsSearch = (await response.text()).includes("Rechercher une entreprise");
    if (holdsSearch && refused === 0) {
      refused += 1;
      return route.abort();
    }
    return route.fulfill({ response });
  });
  await signIn(page, "seven", at(SITES, "seven"));
  await expect.poll(() => refused).toBe(1);
  await openCompany(page);
  await expect(entries(page)).toHaveCount(7);
  await expect(search(page)).toBeFocused();
});
