import { type BrowserContext, expect, type Page, type Request, type Response } from "@playwright/test";

import { entriesOf, entryAt, MENU } from "../src/components/menu-entries";
import { addressOf, COMPANY } from "../src/lib/company-address";
import { companyOf, identifierOf, workspaceOf } from "../tests/support/fake-identifiers.mjs";
import { accountButton, at, axeDefects, choose, companyButton, gate, menuButton, menuCompany, namesHeld, openAccount, openCompany, push, ruleDefects, state } from "./checks";
import { fromEdge, test } from "./test";

// The addresses of the pages (ADR-ARCH-098), in the built application: each one opens, with the company that it names, and only
// for a person whose company it is. That no other page exists is tests/architecture/routes.test.ts's.
const WEB = "http://127.0.0.1:3100";
const STUB = "http://127.0.0.1:4010";
const HIDDEN = "Cette page n'existe pas, ou vous n'y avez pas accès";
const NOT_READ = "Vos informations n'ont pas pu être lues";
const HOME = "Vue d'ensemble";
const ARRIVAL = "Accueil";
const DESKTOP = { width: 1280, height: 800 };
const SETTINGS = `${COMPANY}/settings/members`;
const SITES = `${COMPANY}/sites`;
/** The place of the company that `owner` has without entering one of its workspaces (stub-api.mjs, OWNED). */
const OWNED = 9;

const title = (page: Page) => page.getByRole("heading", { level: 1 }).filter({ visible: true });
/** What a screen reader says by itself in the page, the focus left where it is. */
const told = (page: Page, words: string) => page.getByRole("main").getByRole("status").filter({ visible: true, hasText: new RegExp(`^${words}$`) });
const says = (page: Page, words: string) => page.getByRole("main").getByText(words, { exact: true }).filter({ visible: true });
const hidden = (page: Page) => page.getByRole("heading", { name: HIDDEN, exact: true }).filter({ visible: true });
const nav = (page: Page) => page.getByRole("navigation", { name: "Menu principal" });
/** Where the links of the page lead, those of a page that Next.js keeps hidden left out. */
const ways = (page: Page) =>
  page.evaluate(() => Array.from(document.querySelectorAll("a[href]")).filter((link) => link.checkVisibility()).map((link) => link.getAttribute("href")!));
/** The companies that those links are under. */
const companiesLed = async (page: Page) => [...new Set((await ways(page)).filter((way) => way.startsWith("/companies/")).map((way) => way.split("/")[2]))];

type Stub = { person?: string; delayMs?: number; available?: boolean; organizationAvailable?: boolean | "ended" | "late" };
async function setStub(data: Stub = {}) {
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
const settledAt = async (page: Page, path: string) => {
  await page.goto(path);
  await page.waitForLoadState("networkidle");
};

// The former addresses that changed (ADR-ARCH-098 section 5): none is redirected.
const FORMER = [
  "/boite-de-reception", "/mes-taches", "/chantiers", "/journal-de-chantier", "/documents", "/tableaux-de-bord", "/rapports", "/constats", "/audits-et-inspections",
  "/causeries-securite", "/actions-correctives", "/informations", "/membres", "/roles", "/reglages", "/mon-profil", "/compte-et-securite", "/preferences", "/mes-entreprises", "/creer-mon-entreprise",
];
const REDIRECTS = [
  ["/companies", "/account/companies"],
  ["/account", "/account/profile"],
  [at(`${COMPANY}/safety`), at(`${COMPANY}/safety/constats`)],
  [at(`${COMPANY}/settings`), at(`${COMPANY}/settings/information`)],
];

test.describe("each address", () => {
  test.use({ viewport: DESKTOP });

  // From the menu: menu.spec.ts, "every entry of the list opens its page".
  for (const entry of entriesOf(MENU)) {
    test(`opens directly and by a reload: ${entry.path}`, async ({ page }) => {
      await signIn(page);
      const opens = async () => {
        await expect(title(page)).toHaveText(entry.label);
        await expect(page).toHaveTitle(`${entry.label} - Rocelis`);
        for (const line of [...(entry.sentence ? [entry.sentence] : []), ...(entry.lines ?? [])]) await expect(says(page, line)).toHaveCount(1);
        await expect(hidden(page)).toHaveCount(0);
        await expect(page).toHaveURL(at(entry.path));
      };
      await page.goto(at(entry.path));
      await opens();
      await page.reload();
      await opens();
    });
  }

  test("`/` opens directly and by a reload, under the product's name alone", async ({ page }) => {
    await signIn(page, "two-companies");
    for (const open of [() => page.goto("/"), () => page.reload()]) {
      await open();
      await expect(title(page)).toHaveText(ARRIVAL);
      await expect(page.getByRole("main").getByRole("listitem")).toHaveCount(2);
      await expect(page).toHaveTitle("Rocelis");
      await expect(page).toHaveURL("/");
    }
  });

  test("`/companies/new` opens the founding page", async ({ page }) => {
    await signIn(page, "none");
    for (const open of [() => page.goto("/companies/new"), () => page.reload()]) {
      await open();
      await expect(page.getByLabel("Nom de l'entreprise", { exact: true })).toBeEditable();
      await expect(title(page)).toHaveText("Comment s'appelle votre entreprise ?");
      await expect(page).toHaveURL("/companies/new");
    }
  });

  test("the four entrances without a page lead to one, for now", async ({ page }) => {
    await signIn(page);
    for (const [from, to] of REDIRECTS) {
      const answer = await page.request.get(from, { maxRedirects: 0 });
      expect([answer.status(), new URL(answer.headers().location, WEB).pathname], from).toEqual([307, to]);
      await page.goto(from);
      await expect(page).toHaveURL(to);
      await expect(title(page)).toHaveText(entryAt(to)!.label);
    }
  });

  test("a former address, one that is not built and an unknown one are not found", async ({ page }) => {
    await signIn(page);
    const NOT_BUILT = ["new", workspaceOf("one")].map((last) => at(`${SITES}/${last}`));
    for (const path of [...FORMER, ...NOT_BUILT, at(`${COMPANY}/unknown`), at(`${COMPANY}/settings/unknown`), "/account/unknown", "/companies/new/sites/new", "/field/sign-in/return"]) {
      expect((await page.request.get(path, { maxRedirects: 0 })).status(), path).toBe(404);
    }
  });

  test("the addresses that are not pages are where they were", async ({ request }) => {
    for (const path of ["/sign-in", "/health/ready", "/.well-known/assetlinks.json"]) expect((await request.get(path, { maxRedirects: 0 })).status(), path).toBe(200);
    expect((await request.get("/bff/api/workspaces")).status()).toBe(401);
  });
});

test("two windows keep two companies, each with its links and its rows", async ({ page, context }) => {
  await page.setViewportSize(DESKTOP);
  await signIn(page, "two-companies");
  const other = await context.newPage();
  await other.setViewportSize(DESKTOP);
  // Of the company's own workspaces, and of no other.
  const windows: [Page, number, string[], string][] = [[page, 0, ["Chantier Nord", "Chantier Sud"], "Entreprise de test"], [other, 2, ["Kouadio BTP"], "Kouadio BTP"]];
  const overview = async ([window, index, spaces, company]: (typeof windows)[number]) => {
    await expect(window.locator("main li").filter({ visible: true })).toHaveText(spaces.map((space) => `${company}Espace de travail : ${space}`));
    expect(await companiesLed(window)).toEqual([companyOf("two-companies", index)]);
  };
  for (const one of windows) {
    await settledAt(one[0], at(COMPANY, "two-companies", one[1]));
    await overview(one);
  }
  for (const [window, index] of windows) {
    await nav(window).getByRole("link", { name: "Chantiers", exact: true }).click();
    await expect(title(window)).toHaveText("Chantiers");
    await expect(window).toHaveURL(at(SITES, "two-companies", index));
    await window.reload();
    await window.waitForLoadState("networkidle");
    await expect(window).toHaveURL(at(SITES, "two-companies", index));
    expect(await companiesLed(window)).toEqual([companyOf("two-companies", index)]);
  }
  for (const one of windows) {
    await nav(one[0]).getByRole("link", { name: HOME, exact: true }).click();
    await expect(title(one[0])).toHaveText(HOME);
    await overview(one);
  }
});

test("the answer that opens a company's overview holds nothing of the person's other company, nor any name", async ({ page }) => {
  await page.setViewportSize(DESKTOP);
  await signIn(page, "two-companies");
  for (const [index, other] of [[2, 0], [0, 2]]) {
    await settledAt(page, at(SITES, "two-companies", index));
    // What the page itself is given. The names come with the layout's own read, which carries a number.
    const answers: Promise<string>[] = [];
    const note = (response: Response) => {
      const headers = response.request().headers();
      if (headers.rsc && !headers["next-router-prefetch"] && !headers["x-page-read"]) answers.push(response.text());
    };
    page.on("response", note);
    await nav(page).getByRole("link", { name: HOME, exact: true }).click();
    await expect(page).toHaveURL(at(COMPANY, "two-companies", index));
    await expect(page.locator("main li").filter({ visible: true })).toHaveCount(index === 0 ? 2 : 1);
    await page.waitForLoadState("networkidle");
    page.off("response", note);
    const given = (await Promise.all(answers)).join("\n");
    expect(given).toContain(companyOf("two-companies", index));
    expect(given).not.toContain(companyOf("two-companies", other));
    // The first two workspaces are those of one company, the third is the other's.
    for (const place of [0, 1, 2]) expect(given.includes(workspaceOf("two-companies", place)), `workspace ${place}`).toBe((place === 2) === (index === 2));
    for (const name of ["Entreprise de test", "Kouadio BTP", "Chantier Nord", "Chantier Sud"]) expect(given, name).not.toContain(name);
  }
});

test("each company is entered from « / » and from « Mes entreprises »", { tag: "@dark" }, async ({ page }) => {
  await page.setViewportSize(DESKTOP);
  await signIn(page, "two-companies");
  for (const path of ["/", "/account/companies"]) {
    await settledAt(page, path);
    // None is chosen for the person: the menu leads to none of them.
    await expect(nav(page).getByRole("link")).toHaveText(["Boîte de réception", "Mes tâches"]);
    await expect(page.getByRole("link", { name: "Nouveau chantier" })).toHaveCount(0);
    // One line per company on « / », one per workspace on « Mes entreprises »; then the founding of another one.
    expect(await ways(page)).toEqual(["/inbox", "/tasks", ...(path === "/" ? [0, 2] : [0, 0, 2]).map((index) => at(COMPANY, "two-companies", index)), "/companies/new"]);
    await page.getByRole("main").getByRole("link", { name: "Kouadio BTP" }).click();
    await expect(page).toHaveURL(at(COMPANY, "two-companies", 2));
    await expect(nav(page).getByRole("link", { name: HOME })).toHaveAttribute("aria-current", "page");
  }
});

test("the title of a company's page takes the focus when it is entered by the keyboard", async ({ page }) => {
  await page.setViewportSize(DESKTOP);
  await signIn(page, "two-companies");
  await page.getByRole("main").getByRole("link", { name: "Kouadio BTP" }).focus();
  await page.keyboard.press("Enter");
  await expect(page).toHaveURL(at(COMPANY, "two-companies", 2));
  await expect(title(page)).toBeFocused();
});

/** What a person who may not see it finds at a company's address, whatever the reason. */
const NOT_THEIRS = [
  ["another person's", companyOf("port")],
  ["one that does not exist", identifierOf("no company")],
  ["a malformed identifier", "not-an-identifier"],
  ["their own in upper case", undefined],
  ["a path in an identifier", "..%2f..%2fsign-in"],
  ["words in an identifier", "Entreprise%20de%20test"],
] as const;

for (const person of ["one", "two-companies", "none", "owner"]) {
  test(`a company that is not theirs, does not exist or is malformed is one answer: ${person}`, async ({ page }) => {
    test.setTimeout(90_000);
    await page.setViewportSize(DESKTOP);
    await signIn(page, person);
    const home = (await ways(page)).filter((way) => !way.startsWith("/companies/") || person !== "two-companies");
    for (const route of [COMPANY, SITES, SETTINGS]) {
      const seen = new Set<string>();
      for (const [name, id] of NOT_THEIRS) {
        const asked = id ?? companyOf(person).toUpperCase();
        const answer = await page.goto(addressOf(route, asked));
        await expect(hidden(page), `${route}, ${name}`).toHaveCount(1);
        await page.waitForLoadState("networkidle");
        await expect(title(page)).toHaveCount(1);
        const body = await page.getByRole("main").innerText();
        seen.add(JSON.stringify([answer!.status(), answer!.headers()["x-robots-tag"], body]));
        // The menu of « / », and nothing under the identifier asked.
        const led = await ways(page);
        expect(led.filter((way) => way.toLowerCase().includes(asked.toLowerCase()) && !home.includes(way))).toEqual([]);
        for (const way of led) expect([...home, "/"], `${route}, ${name}`).toContain(way);
        await expect(nav(page)).toHaveCount(person === "none" ? 0 : 1);
      }
      expect([...seen], "the same status and the same words").toHaveLength(1);
      expect(JSON.parse([...seen][0])[0]).toBe(200);
    }
    await page.getByRole("link", { name: "Revenir à l'accueil" }).click();
    // A person's only company is opened (BP001-AC-26).
    await expect(page).toHaveURL(person === "one" || person === "owner" ? at(COMPANY, person) : "/");
    await expect(title(page)).toHaveText({ none: "Vous n'avez pas encore d'entreprise sur Rocelis.", "two-companies": ARRIVAL }[person] ?? HOME);
  });
}

for (const [size, viewport] of [["phone", { width: 390, height: 844 }], ["desktop", DESKTOP]] as const) {
  for (const person of ["one", "none"]) {
    test(`the hidden company's page meets the rules: ${size}, ${person}`, { tag: "@dark" }, async ({ page }, testInfo) => {
      await page.setViewportSize(viewport);
      await signIn(page, person);
      await settledAt(page, at(COMPANY, "port"));
      await expect(hidden(page)).toHaveCount(1);
      await page.screenshot({ path: `test-results/screens/${testInfo.project.name}-${size}-company-hidden-${person}.png` });
      expect(await ruleDefects(page)).toEqual([]);
      expect(await axeDefects(page)).toEqual({ violations: [], undecidedContrast: [] });
      await expect(title(page)).toHaveText(person === "none" ? HIDDEN : HOME);
      await expect(menuButton(page)).toHaveCount(person === "none" ? 0 : 1);
    });
  }
}

test("a company owned without entering a workspace opens its settings, and nothing else", async ({ page }) => {
  await page.setViewportSize(DESKTOP);
  for (const person of ["owner", "owner-alone"]) {
    await signIn(page, person);
    for (const { path, label, lines } of MENU.settings) {
      await settledAt(page, at(path, person, OWNED));
      await expect(title(page)).toHaveText(label);
      for (const line of lines!) await expect(says(page, line)).toHaveCount(1);
      // No entry leads under another company of theirs, nor to these pages.
      await expect(nav(page).getByRole("link", { name: "Chantiers", exact: true })).toHaveAttribute("href", at(SITES, person, OWNED));
      expect(await companiesLed(page)).toEqual([companyOf(person, OWNED)]);
      expect((await ways(page)).filter((way) => way.includes("/settings"))).toEqual([]);
      // Nor does the menu name another one above those entries.
      await expect(companyButton(page)).toHaveText("Mes entreprises");
      await expect(menuCompany(page)).toHaveCount(0);
    }
    // The other pages say what the API would: it lets them read nothing there.
    await settledAt(page, at(SITES, person, OWNED));
    await expect(hidden(page)).toHaveCount(1);
    expect(await companiesLed(page)).toEqual(person === "owner" ? [companyOf("owner")] : []);
    if (person === "owner") await expect(menuCompany(page)).toContainText("Entreprise de test");
    await choose(page, "Se déconnecter");
    await expect(state(page, "signed-out")).toBeVisible();
  }
});

for (const [name, to, ends] of [
  ["their other company", at(SITES, "owner"), companyOf("owner")],
  ["the settings of a company that is not theirs", at(SETTINGS, "port"), companyOf("owner")],
  ["no company", "/inbox", companyOf("owner")],
] as const) {
  test(`the company that a settings page told the menu is that page's alone: then ${name}`, async ({ page }) => {
    await page.setViewportSize(DESKTOP);
    await signIn(page, "owner");
    // The page that follows is known to the browser already, all but what its company decides.
    await settledAt(page, to);
    await push(page, at(SETTINGS, "owner", OWNED));
    await expect.poll(() => companiesLed(page)).toEqual([companyOf("owner", OWNED)]);
    await page.waitForLoadState("networkidle");
    await setStub({ delayMs: 1500 });
    // Every address of the document, at each image from the change of path on.
    await page.evaluate((former) => {
      const kept = window as unknown as { __stale: string[] };
      kept.__stale = [];
      const look = () => {
        const led = Array.from(document.querySelectorAll("nav a[href]")).filter((link) => link.checkVisibility()).map((link) => link.getAttribute("href")!);
        if (!location.pathname.includes(former)) kept.__stale.push(...led.filter((way) => way.includes(former)));
        requestAnimationFrame(look);
      };
      requestAnimationFrame(look);
    }, companyOf("owner", OWNED));
    await push(page, to);
    await expect(page).toHaveURL(to);
    await expect(nav(page)).toBeVisible();
    await expect.poll(() => companiesLed(page)).toEqual([ends]);
    // A page of « Réglages » waits for two of the reads that are slowed, one after the other, and may be read again meanwhile.
    await expect(to.includes("/settings") ? hidden(page) : title(page)).toHaveText(to.includes("/settings") ? HIDDEN : entryAt(to)!.label, { timeout: 15_000 });
    await page.waitForLoadState("networkidle");
    expect(await companiesLed(page)).toEqual([ends]);
    expect(await page.evaluate(() => (window as unknown as { __stale: string[] }).__stale)).toEqual([]);
  });
}

test("the focus stays on an entry that needs no company while the others come", async ({ page }) => {
  await page.setViewportSize(DESKTOP);
  await signIn(page);
  await setStub({ delayMs: 1800 });
  await page.goto("/", { waitUntil: "commit" });
  const inbox = nav(page).getByRole("link", { name: "Boîte de réception" });
  await expect(nav(page).locator("[data-entry-place]").first()).toBeVisible();
  const places = await nav(page).boundingBox();
  const before = await nav(page).getByRole("link", { name: "Mes tâches" }).boundingBox();
  await inbox.focus();
  await expect(nav(page).getByRole("link", { name: "Chantiers" })).toBeVisible({ timeout: 10_000 });
  await expect(inbox).toBeFocused();
  expect([await nav(page).boundingBox(), await nav(page).getByRole("link", { name: "Mes tâches" }).boundingBox()]).toEqual([places, before]);
});

test("after a change of person, no row nor name of the former one is there, and a link of theirs opens nothing", async ({ page, context }) => {
  await page.setViewportSize(DESKTOP);
  await signIn(page, "two-companies");
  await settledAt(page, at(COMPANY, "two-companies"));
  const rows = page.locator("main li").filter({ visible: true });
  await expect(rows).toHaveCount(2);
  const tab: Page = await (context as BrowserContext).newPage();
  await tab.goto("/");
  await choose(tab, "Se déconnecter");
  await expect(state(tab, "signed-out")).toBeVisible();
  await signIn(tab, "same-name");

  // The read of the person who is there now is held: nothing that names a company is shown until it comes. The entries of the
  // menu stay, as tab-return.spec.ts asks: each holds an identifier, no name.
  let reads = 0;
  await page.route((url) => url.origin === WEB, async (route) => {
    // The first one never gets an answer; opening an entry asks again.
    if (route.request().headers()["x-page-read"] && reads++ === 0) return;
    await route.fallback();
  });
  await page.evaluate(() => void window.dispatchEvent(new Event("focus")));
  await expect.poll(() => reads).toBe(1);
  await expect(rows).toHaveCount(0);
  expect(await page.evaluate(namesHeld, ["Entreprise de test", "Chantier Nord", "Chantier Sud"])).toEqual([]);
  await nav(page).getByRole("link", { name: "Chantiers", exact: true }).click();
  await expect(hidden(page)).toHaveCount(1);
  // Then the menu is that of the person who is there.
  await expect.poll(() => companiesLed(page)).toEqual([companyOf("same-name")]);
  await expect(hidden(page)).toHaveCount(1);
  await expect(menuCompany(page)).toHaveText("Kouadio BTP");
});

test("a read that fails and a session that is over are never told as a hidden company", async ({ page }) => {
  await page.setViewportSize(DESKTOP);
  await signIn(page, "owner");
  const notRead = page.getByRole("heading", { name: NOT_READ, exact: true }).filter({ visible: true });
  for (const [stub, path] of [[{ available: false }, at(SITES, "owner")], [{ organizationAvailable: false }, at(SETTINGS, "owner", OWNED)]] as const) {
    await setStub(stub);
    await settledAt(page, path);
    await expect(notRead).toHaveCount(1);
    await expect(hidden(page)).toHaveCount(0);
    await expect(title(page)).toHaveCount(1);
    await setStub();
    await page.getByRole("button", { name: "Réessayer" }).click();
    await expect(notRead).toHaveCount(0);
    await expect(title(page)).toHaveText(entryAt(path)!.label);
  }
  // Over for the read of the company alone: the page is asked for once more, and not without end.
  await setStub({ organizationAvailable: "ended" });
  const asked: string[] = [];
  page.on("request", (request) => {
    if (new URL(request.url()).pathname === at(SETTINGS, "owner", OWNED) && !request.isNavigationRequest()) asked.push(request.url());
  });
  await page.goto(at(SETTINGS, "owner", OWNED));
  await expect(notRead).toHaveCount(1);
  await expect(title(page)).toHaveCount(1);
  await page.waitForTimeout(3500);
  expect(asked.length).toBeGreaterThan(0);
  expect(asked.length).toBeLessThanOrEqual(2);
  await expect(hidden(page)).toHaveCount(0);
  await setStub();
  await page.getByRole("button", { name: "Réessayer" }).click();
  await expect(notRead).toHaveCount(0);
  await expect(says(page, "Inviter une personne.")).toHaveCount(1);
  // Over for the service altogether.
  await fetch(`${STUB}/__stub/end-sessions`, { method: "POST" });
  await page.goto(at(SETTINGS, "owner", OWNED));
  await expect(title(page)).toHaveText("Connexion");
  await expect(page.getByRole("button", { name: "Se connecter", exact: true })).toBeVisible();
  await expect(hidden(page)).toHaveCount(0);
});

// Design check V3 of issue 656: "no company name, no person's name or identifier in an address".
test("no address holds the name of a company, of a workspace or of a person, nor an account's identifier", async ({ page }) => {
  test.setTimeout(120_000);
  await page.setViewportSize(DESKTOP);
  const { accounts } = (await (await fetch(`${STUB}/__stub/secrets`)).json()) as { accounts: string[] };
  const addresses: string[] = [];
  page.on("request", (request) => addresses.push(request.url()));
  page.on("framenavigated", (frame) => addresses.push(frame.url()));
  const NAMES = ["Aïcha", "N'Guessan", "Entreprise de test", "Chantier Nord", "Chantier Sud", "Kouadio"];
  for (const person of ["own-name", "two-companies"]) {
    await signIn(page, person);
    for (const { path } of entriesOf(MENU)) await settledAt(page, at(path, person));
    await openAccount(page);
    await page.keyboard.press("Escape");
    await (await openCompany(page)).getByRole("menuitem", { name: "Mes entreprises" }).click();
    await expect(page).toHaveURL("/account/companies");
    await choose(page, "Se déconnecter");
    await expect(state(page, "signed-out")).toBeVisible();
  }
  // A company founded under a person's own name.
  await signIn(page, "none");
  await page.goto("/companies/new");
  await page.getByLabel("Nom de l'entreprise", { exact: true }).fill("Aïcha N'Guessan");
  await page.getByRole("button", { name: "Créer mon entreprise", exact: true }).click();
  await expect(page).toHaveURL(/\/companies\/[0-9a-f-]{36}$/);
  // A second one, from « Mes entreprises », with what that page showed; then the way into each, from « / ».
  await settledAt(page, "/account/companies");
  await page.getByRole("link", { name: "Créer une autre entreprise" }).click();
  await page.getByLabel("Nom de l'entreprise", { exact: true }).fill("Kouadio BTP");
  await page.getByRole("button", { name: "Créer mon entreprise", exact: true }).click();
  await expect(page).toHaveURL(/\/companies\/[0-9a-f-]{36}$/);
  await settledAt(page, "/");
  await page.getByRole("link", { name: "Ouvrir Aïcha N'Guessan" }).click();
  await expect(page).toHaveURL(/\/companies\/[0-9a-f-]{36}$/);

  expect(addresses.length).toBeGreaterThan(100);
  const plain = (text: string) => text.normalize("NFD").replace(/\p{M}/gu, "").toLowerCase().replace(/[^a-z0-9]/g, "");
  const own = addresses.filter((address) => address.startsWith(WEB));
  const sought = [...NAMES, ...accounts].map(plain);
  const read = (address: string) => plain(decodeURIComponent(decodeURIComponent(address.slice(WEB.length).replace(/\+/g, " "))));
  // The search finds a name however it is written.
  expect(read(`${WEB}/x?name=A%25C3%25AFcha+N%27Guessan`)).toContain(sought[0]);
  expect(own.filter((address) => sought.some((name) => read(address).includes(name)))).toEqual([]);
});

test("what an address adds after the page chooses nothing", async ({ page }) => {
  await page.setViewportSize(DESKTOP);
  await signIn(page, "two-companies");
  await settledAt(page, `/?workspace=${workspaceOf("two-companies", 2)}`);
  await expect(page.locator("main li").filter({ visible: true })).toHaveCount(2);
  expect(new Set(await companiesLed(page))).toEqual(new Set([...[0, 2].map((index) => companyOf("two-companies", index)), "new"]));
});

// Design check V16 of issue 656: "`next build` keeps a static part under `C`, read held back shows frame and title first".
test.describe("while a page of a company is read", () => {
  test.use({ viewport: DESKTOP });

  for (const entry of entriesOf(MENU).filter(({ path }) => path.startsWith(COMPANY))) {
    test(`the shell, then the frame and the title, then the company: ${entry.path}`, async ({ page, browser, baseURL }) => {
      await signIn(page);
      // The part made at build time, the same for everybody: it is sent before the session is even looked for.
      // Without scripts, nothing of the rest takes its place.
      const still = await browser.newContext({ baseURL, javaScriptEnabled: false, storageState: await page.context().storageState(), extraHTTPHeaders: fromEdge(test.info().testId) });
      const shell = await still.newPage();
      await shell.goto(at(entry.path));
      await expect(shell.getByRole("banner")).toHaveCount(1);
      await expect(shell.getByRole("main")).toContainText("Lecture en cours");
      await still.close();

      await setStub({ delayMs: 1800 });
      await page.goto(at(entry.path), { waitUntil: "commit" });
      await expect(title(page)).toHaveText(entry.label);
      await expect(state(page, "signed-in")).toContainText("Lecture en cours");
      await expect(nav(page).locator("[data-entry-place]").first()).toBeVisible();
      expect(await companiesLed(page)).toEqual([]);
      await expect(nav(page).getByRole("link", { name: "Chantiers", exact: true })).toBeVisible({ timeout: 10_000 });
      await expect(accountButton(page)).toBeVisible();
      for (const line of entry.lines ?? []) await expect(says(page, line)).toHaveCount(1);
    });
  }

  test("the company's own read, held once the workspaces are known, shows the frame, the title and the waiting state", async ({ page }) => {
    await signIn(page, "owner");
    await setStub({ organizationAvailable: "late" });
    await page.goto(at(SETTINGS, "owner", OWNED), { waitUntil: "commit" });
    // The workspaces are known: the menu leads to the company that they give, as on « / ».
    await expect.poll(() => companiesLed(page)).toEqual([companyOf("owner")]);
    await expect(title(page)).toHaveText(entryAt(SETTINGS)!.label);
    await expect(says(page, "Lecture en cours")).toHaveCount(1);
    await expect(told(page, "Lecture en cours")).toHaveCount(1);
    await expect.poll(() => companiesLed(page)).toEqual([companyOf("owner", OWNED)]);
    await expect(says(page, "Lecture en cours")).toHaveCount(0);
    await expect(title(page)).toHaveText(entryAt(SETTINGS)!.label);
  });

  test("what the router asks ahead of time is the same for every company and every account", async ({ page }) => {
    /** The answer to each part that the router asks ahead of time, for each of these companies of a person. */
    const ahead = async (person: string, companies: number[]) => {
      await signIn(page, person);
      const asked = new Map<string, Request>();
      const note = (request: Request) => {
        const headers = request.headers();
        if (!headers["next-router-prefetch"] || !/^\/companies\/(?!new$)[^/]+$/.test(new URL(request.url()).pathname)) return;
        const part = headers["next-router-segment-prefetch"] ?? "the page";
        if (!asked.has(part)) asked.set(part, request);
      };
      page.on("request", note);
      await settledAt(page, "/account/companies");
      await expect(page.getByRole("main").getByRole("listitem").first()).toBeVisible();
      await page.waitForLoadState("networkidle");
      page.off("request", note);
      // The router asks some parts once for all the companies that a page links: each part is asked again here for each
      // of them, in the router's own words and with the person's session.
      const answers = [];
      for (const id of companies.map((index) => companyOf(person, index))) {
        const parts: Record<string, string> = {};
        for (const [part, request] of asked) {
          const from = new URL(request.url()).pathname.split("/")[2];
          const headers = Object.fromEntries(Object.entries(request.headers()).map(([name, value]) => [name, value.replaceAll(from, id)]));
          const response = await page.request.get(request.url().replace(from, id), { headers });
          expect(response.status(), part).toBe(200);
          expect(response.headers()["content-type"], part).toContain("text/x-component");
          // Next.js gives the metadata's element a key drawn at random for each answer: that key alone is set aside.
          parts[part] = (await response.text()).replaceAll(id, "{companyId}").replace(/(\["\$","\$L[0-9a-f]+",)"[\w-]{20,24}"/g, '$1"{key}"');
        }
        answers.push(parts);
      }
      await choose(page, "Se déconnecter");
      await expect(state(page, "signed-out")).toBeVisible();
      return answers;
    };
    // Two companies of one person, then another person's in the same browser.
    const [first, second] = await ahead("two-companies", [0, 2]);
    const [other] = await ahead("same-name", [0]);
    expect(Object.keys(first).sort()).toEqual(["/_tree", "the page"]);
    // The same parts, and the same to the letter, whoever asks and for whichever company: no name, row, right or count can be in one.
    expect(second).toEqual(first);
    expect(other).toEqual(first);
    for (const [part, text] of Object.entries(first)) {
      expect(text, part).not.toBe("");
      expect(text, part).not.toMatch(/[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-8[0-9a-f]{3}-[0-9a-f]{12}/);
    }
  });

  test("going to a company whose answer is held shows the frame, its title and its waiting state at once", async ({ page }) => {
    await signIn(page, "two-companies");
    await settledAt(page, "/account/companies");
    const { open, opened } = gate();
    let asked = 0;
    await page.route((url) => url.origin === WEB, async (route) => {
      const headers = route.request().headers();
      if (!headers.rsc || headers["next-router-prefetch"]) return route.fallback();
      asked++;
      await opened;
      await route.fallback().catch(() => {});
    });
    await page.getByRole("main").getByRole("link", { name: "Kouadio BTP" }).click();
    await expect.poll(() => asked).toBeGreaterThan(0);
    await expect(page).toHaveURL(at(COMPANY, "two-companies", 2));
    await expect(title(page)).toHaveText(HOME);
    await expect(says(page, "Lecture en cours")).toHaveCount(1);
    await expect(told(page, "Lecture en cours")).toHaveCount(1);
    await expect(nav(page)).toBeVisible();
    await expect(page.locator("main li").filter({ visible: true })).toHaveCount(0);
    open();
    await expect(page.locator("main li").filter({ visible: true })).toHaveText(["Kouadio BTPEspace de travail : Kouadio BTP"]);
    await expect(says(page, "Lecture en cours")).toHaveCount(0);
  });
});
