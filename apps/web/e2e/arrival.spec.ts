import { type BrowserContext, expect, type Page } from "@playwright/test";

import { COMPANY } from "../src/lib/company-address";
import { companyOf } from "../tests/support/fake-identifiers.mjs";
import { at, choose, foundByCall, gate, push, state } from "./checks";
import { test } from "./test";

// Where `/` leads a signed-in person, by the companies they may enter, and the founding of another one (issue #604,
// BP001-AC-26, BP001-AC-03, BP001-AC-25, ADR-ARCH-098 section 3). Each state's look is e2e/company.spec.ts's.
const WEB = "http://127.0.0.1:3100";
const STUB = "http://127.0.0.1:4010";
const FOUNDING = "/companies/new";
const COMPANIES = "/account/companies";

const NONE = "Vous n'avez pas encore d'entreprise sur Rocelis.";
const ADVICE = "Si votre entreprise utilise déjà Rocelis, adressez-vous à la personne qui en est responsable.";
const NOT_READ = "Vos informations n'ont pas pu être lues";
const FOUNDED = "Votre entreprise est créée sur Rocelis.";
const UNCONFIRMED = "Nous ne savons pas encore si votre entreprise est créée.";
const PHONE = { width: 390, height: 844 };
const DESKTOP = { width: 1280, height: 800 };

const title = (page: Page) => page.getByRole("heading", { level: 1 }).filter({ visible: true });
const main = (page: Page) => page.getByRole("main").filter({ visible: true });
const waiting = (page: Page) => main(page).getByText("Lecture en cours", { exact: true }).filter({ visible: true });
const notRead = (page: Page) => page.getByRole("heading", { level: 2, name: NOT_READ, exact: true }).filter({ visible: true });
const invitation = (page: Page) => page.getByRole("link", { name: "Créer mon entreprise", exact: true });
const another = (page: Page) => page.getByRole("link", { name: "Créer une autre entreprise", exact: true });
/** The same choice, on the founding page. */
const anotherThere = (page: Page) => page.getByRole("button", { name: "Créer une autre entreprise", exact: true });
const retry = (page: Page) => page.getByRole("button", { name: "Réessayer", exact: true });
const ways = (page: Page) => main(page).getByRole("listitem").getByRole("link");
const companyField = (page: Page) => page.getByLabel("Nom de l'entreprise", { exact: true });
const create = (page: Page) => page.getByRole("button", { name: "Créer mon entreprise", exact: true });

type Stub = { person?: string; delayMs?: number; available?: boolean };
async function setStub(data: Stub = {}) {
  expect((await fetch(`${STUB}/__stub/state`, { method: "POST", body: JSON.stringify(data) })).status).toBe(204);
}
/** Changes who signs in next, or who enters the companies founded, and forgets nothing. */
async function setFounding(data: { person?: string; sharedWith?: string }) {
  expect((await fetch(`${STUB}/__stub/founding`, { method: "POST", body: JSON.stringify(data) })).status).toBe(204);
}
test.beforeEach(() => setStub());
test.afterEach(() => setStub());

/** Signs in as who the stub has next. */
async function signInNext(page: Page) {
  await page.goto("/");
  await page.getByRole("button", { name: "Se connecter" }).click();
  await expect(state(page, "signed-in")).toBeVisible();
  await expect(title(page)).toBeVisible();
  await page.waitForLoadState("networkidle");
}
async function signIn(page: Page, person: string) {
  await setStub({ person });
  await signInNext(page);
}

/** The addresses that the page takes, in their order, those changed without loading the document included. */
function taken(page: Page) {
  const addresses: string[] = [];
  page.on("framenavigated", (frame) => void (frame === page.mainFrame() && addresses.push(new URL(frame.url()).pathname)));
  return addresses;
}

/** The pages that the browser or the router asks for to go there, whether or not it arrives; what is asked ahead of time is not one. */
function goings(page: Page) {
  const addresses: string[] = [];
  page.on("request", (request) => {
    const headers = request.headers();
    const ahead = headers["next-router-prefetch"] ?? headers["next-router-segment-prefetch"];
    if (request.isNavigationRequest() || (headers.rsc && !ahead)) addresses.push(new URL(request.url()).pathname);
  });
  return addresses;
}

/** What each opening of a founding says that the person was shown. */
function openings(page: Page) {
  const asked: { shown: string[] }[] = [];
  page.on("request", (request) => void (request.url() === `${WEB}/bff/founding/opening` && asked.push(request.postDataJSON() as { shown: string[] })));
  return asked;
}

/** Holds the page's own reads until `open`; gives how many were asked. */
async function heldReads(page: Page) {
  const { open, opened } = gate();
  const held = { open, count: 0 };
  await page.route((url) => url.origin === WEB, async (route) => {
    if (!route.request().headers()["x-page-read"]) return route.fallback();
    held.count += 1;
    await opened;
    await route.continue().catch(() => {});
  });
  return held;
}

/** `/` once more in the same document, by the link of a page whose company is hidden. */
async function homeByLink(page: Page) {
  await push(page, at(COMPANY, "port"));
  await page.getByRole("link", { name: "Revenir à l'accueil" }).filter({ visible: true }).click();
  await expect(page).toHaveURL("/");
}

const returned = (page: Page) => page.evaluate(() => void window.dispatchEvent(new Event("focus")));

test("BP001_AC_26_none_the_person_is_invited_to_found_a_company_and_reaches_the_founding_page", async ({ page }) => {
  await signIn(page, "none");
  await expect(page).toHaveURL("/");
  await expect(title(page)).toHaveText(NONE);
  // In sight without scrolling, the one main action, before the advice.
  await expect(invitation(page)).toBeInViewport({ ratio: 1 });
  await expect(page.locator('[data-slot="button"].bg-primary').filter({ visible: true })).toHaveCount(1);
  await expect(page.getByText(ADVICE, { exact: true })).toBeVisible();
  expect((await page.getByText(ADVICE).boundingBox())!.y).toBeGreaterThan((await invitation(page).boundingBox())!.y);
  await expect(another(page)).toHaveCount(0);
  await invitation(page).click();
  await expect(page).toHaveURL(FOUNDING);
  await expect(companyField(page)).toBeEditable();
});

test("the invitation shows the founding page as soon as it is pressed", async ({ page }) => {
  await setStub({ person: "none" });
  const ahead: string[] = [];
  page.on("request", (request) => void (request.headers()["next-router-prefetch"] && ahead.push(new URL(request.url()).pathname)));
  await signInNext(page);
  await expect.poll(() => ahead).toContain(FOUNDING);
  const { open, opened } = gate();
  await page.route((url) => url.pathname === FOUNDING, async (route) => (await opened, route.continue()));
  await invitation(page).click();
  // What the press itself asked is still held.
  await expect(page).toHaveURL(FOUNDING);
  await expect(page.getByText("Lecture en cours").filter({ visible: true }).first()).toBeVisible();
  await expect(title(page).filter({ hasText: NONE })).toHaveCount(0);
  open();
  await expect(companyField(page)).toBeEditable();
});

test("BP001_AC_26_one_the_person_arrives_in_their_company_without_a_press", async ({ page }) => {
  await setStub({ person: "one" });
  const addresses = taken(page);
  await signInNext(page);
  await expect(page).toHaveURL(at(COMPANY));
  await expect(title(page)).toHaveText("Vue d'ensemble");
  // `/` leaves no place in the history: Back does not meet it, nor is led forward again.
  await page.goto("/sign-in");
  await page.goto("/");
  await expect(page).toHaveURL(at(COMPANY));
  await page.goBack();
  await expect(page).toHaveURL("/sign-in");
  expect(addresses.filter((address) => address.startsWith("/companies/") && address !== at(COMPANY))).toEqual([]);

  // Another one is offered from « Mes entreprises » only.
  await page.goto("/");
  await expect(page).toHaveURL(at(COMPANY));
  await expect(another(page)).toHaveCount(0);
  await page.goto(COMPANIES);
  await expect(another(page)).toBeVisible();
});

for (const [size, viewport] of [["phone", PHONE], ["desktop", DESKTOP]] as const) {
  test(`BP001_AC_26_several_each_company_has_its_way_in_and_none_is_chosen: ${size}`, { tag: "@dark" }, async ({ page }, { project }) => {
    await page.setViewportSize(viewport);
    const addresses = taken(page);
    // Two workspaces of one company are one line.
    await signIn(page, "two-companies");
    await expect(page).toHaveURL("/");
    await expect(ways(page)).toHaveText(["Ouvrir Entreprise de test", "Ouvrir Kouadio BTP"]);
    for (const [place, index] of [[0, 0], [1, 2]]) await expect(ways(page).nth(place)).toHaveAttribute("href", at(COMPANY, "two-companies", index));
    // All alike, no main action, and the founding of another one below and apart.
    await expect(main(page).locator(".bg-primary")).toHaveCount(0);
    const [first, second, last] = await Promise.all([ways(page).nth(0), ways(page).nth(1), another(page)].map(async (link) => (await link.boundingBox())!));
    expect(last.y - (second.y + second.height)).toBeGreaterThan(second.y - (first.y + first.height));
    expect([second.x, second.width, last.x, last.width]).toEqual([first.x, first.width, first.x, first.width]);
    await expect(main(page).getByText("Aucun chantier pour le moment.")).toHaveCount(0);
    expect(addresses.filter((address) => address.startsWith("/companies/"))).toEqual([]);
    await page.goto(COMPANIES);
    await expect(another(page)).toBeVisible();
    await page.screenshot({ path: `test-results/screens/${project.name}-${size}-companies-another.png`, fullPage: true });
    await page.goto("/");
    await ways(page).nth(1).click();
    await expect(page).toHaveURL(at(COMPANY, "two-companies", 2));
  });
}

test("BP001_AC_26_a_read_that_fails_is_told_and_opens_nothing_until_it_succeeds", async ({ page }) => {
  await signIn(page, "one");
  await setStub({ available: false });
  const addresses = taken(page);
  await page.goto("/");
  await expect(notRead(page)).toBeVisible();
  await page.waitForLoadState("networkidle");
  await expect(retry(page)).toBeVisible();
  for (const offer of [invitation(page), another(page), ways(page), page.getByText(NONE)]) await expect(offer).toHaveCount(0);
  expect(await page.locator("body").innerText()).not.toMatch(/pas encore d'entreprise/);
  expect(new Set(addresses)).toEqual(new Set(["/"]));
  await setStub();
  await retry(page).click();
  await expect(page).toHaveURL(at(COMPANY));
});

test("`/` opened again in the same document follows its present read, never the former one", async ({ page }) => {
  await signIn(page, "none");
  const first = await foundByCall(page, "Kouadio BTP");
  await page.goto("/");
  await expect(page).toHaveURL(`/companies/${first}`);
  await foundByCall(page, "Yao Bâtiment");
  await page.waitForLoadState("networkidle");

  const [addresses, asked] = [taken(page), goings(page)];
  await homeByLink(page);
  await expect(ways(page)).toHaveText(["Ouvrir Kouadio BTP", "Ouvrir Yao Bâtiment"]);
  await page.waitForLoadState("networkidle");
  await expect(page).toHaveURL("/");
  expect(addresses).not.toContain(`/companies/${first}`);
  expect(asked).toContain("/");
  expect(asked).not.toContain(`/companies/${first}`);
});

test("`/` opened again in the same document waits for its read, and leads nowhere when it fails", async ({ page }) => {
  await signIn(page, "one");
  await expect(page).toHaveURL(at(COMPANY));
  await push(page, at(COMPANY, "port"));
  const link = page.getByRole("link", { name: "Revenir à l'accueil" }).filter({ visible: true });
  await expect(link).toBeVisible();
  await page.waitForLoadState("networkidle");
  const reads = await heldReads(page);
  const [addresses, asked] = [taken(page), goings(page)];
  await link.click();
  await expect(page).toHaveURL("/");
  await expect(waiting(page)).toBeVisible();
  await expect.poll(() => reads.count).toBeGreaterThan(0);
  // Long enough for an effect that would act on the former answer.
  await page.waitForTimeout(500);
  expect([...addresses, ...asked]).not.toContain(at(COMPANY));
  await setStub({ available: false });
  reads.open();
  await expect(notRead(page)).toBeVisible();
  await expect(invitation(page).or(another(page))).toHaveCount(0);
  expect(asked).toContain("/");
  expect([...addresses, ...asked]).not.toContain(at(COMPANY));
  await page.waitForLoadState("networkidle");
  await setStub();
  await retry(page).click();
  await expect(page).toHaveURL(at(COMPANY));
});

test("the invitation is withheld while a return to the tab is read, and gone when that read fails", async ({ page }) => {
  await signIn(page, "none");
  await invitation(page).focus();
  const reads = await heldReads(page);
  await returned(page);
  await expect(waiting(page)).toBeVisible();
  await expect.poll(() => reads.count).toBeGreaterThan(0);
  for (const former of [invitation(page), page.getByText(NONE), page.getByText(ADVICE)]) await expect(former).toHaveCount(0);
  await setStub({ available: false });
  reads.open();
  await expect(notRead(page)).toBeVisible();
  await expect(retry(page)).toBeVisible();
  await expect(invitation(page)).toHaveCount(0);
  await page.waitForLoadState("networkidle");
  await setStub();
  await retry(page).click();
  await expect(invitation(page)).toBeVisible();
});

test("the invitation keeps the focus through a return to the tab, and takes none that is elsewhere", async ({ page }) => {
  await signIn(page, "none");
  for (const [focused, wanted] of [[invitation(page), invitation(page)], [title(page), title(page)]]) {
    await focused.focus();
    const answered = page.waitForResponse((response) => !!response.request().headers()["x-page-read"]);
    await returned(page);
    await answered;
    await expect(invitation(page)).toBeVisible();
    await expect(wanted).toBeFocused();
  }
});

type Moved = { at: number; menu?: string; frame: boolean; what: string };

for (const [size, viewport] of [["phone", PHONE], ["desktop", DESKTOP]] as const) {
  for (const [person, arrived] of [["none", invitation], ["several", another]] as const) {
    test(`from the waiting state on, nothing that stays in view moves: ${person}, ${size}`, { tag: "@dark" }, async ({ page }, { project }) => {
      await page.setViewportSize(viewport);
      await signIn(page, person);
      // Every shift from the first image on, none set aside: what moved, and whether it is only what holds the page's content.
      await page.addInitScript(() => {
        const kept = window as unknown as { __moved: Moved[]; __places: string[] };
        [kept.__moved, kept.__places] = [[], []];
        const look = () => {
          const heading = Array.from(document.querySelectorAll("h1")).find((element) => element.textContent?.startsWith("Vous n'avez pas encore"));
          if (heading?.checkVisibility()) {
            const { x, y } = heading.getBoundingClientRect();
            if (kept.__places.at(-1) !== `${x} ${y}`) kept.__places.push(`${x} ${y}`);
          }
          requestAnimationFrame(look);
        };
        look();
        new PerformanceObserver((list) => {
          for (const entry of list.getEntries() as unknown as { startTime: number; sources: { node?: Node }[] }[]) {
            for (const { node } of entry.sources) {
              const element = node instanceof Element ? node : node?.parentElement;
              kept.__moved.push({
                at: entry.startTime,
                menu: element?.closest("nav") ? (element.textContent ?? "") : undefined,
                frame: !!element?.querySelector("h1, [data-kept-place]"),
                what: element?.outerHTML.slice(0, 200) ?? "gone",
              });
            }
          }
        }).observe({ type: "layout-shift", buffered: true });
      });
      await setStub({ person, delayMs: 1500 });
      await page.goto("/", { waitUntil: "commit" });
      await expect(waiting(page)).toBeVisible();
      await page.screenshot({ path: `test-results/screens/${project.name}-${size}-arrival-waiting.png` });
      await expect(arrived(page)).toBeVisible({ timeout: 10_000 });
      await page.waitForLoadState("networkidle");
      const { moved, places } = await page.evaluate(() => {
        const { __moved, __places } = window as unknown as { __moved: Moved[]; __places: string[] };
        return { moved: __moved, places: __places };
      });
      if (person === "none") {
        // The read takes the product's frame away, and all that was in it, in one image: what holds the new content is all that
        // is there before and after it. That content never moves, from the first image that shows it.
        // Of what was in that frame, two entries of the menu move just before it goes.
        expect(moved.filter(({ frame, menu }) => !frame && !["Boîte de réception", "Mes tâches"].includes(menu!))).toEqual([]);
        expect(new Set(moved.filter(({ frame }) => frame).map(({ at }) => at)).size).toBeLessThanOrEqual(1);
        expect(places).toHaveLength(1);
      } else {
        // The menu alone, on a wide screen: the places of a company's entries go once there are several (e2e/menu.spec.ts).
        expect(moved.filter(({ menu }) => menu === undefined)).toEqual([]);
        expect(moved.every(({ menu }) => ["Boîte de réception", "Mes tâches"].includes(menu!)), JSON.stringify(moved)).toBe(true);
        if (size === "phone") expect(moved).toEqual([]);
      }
    });
  }
}

/** Counts how many times the confirmation comes into a region that announces it, and whether that one was there, empty, before. */
const watchAnnouncements = (page: Page) =>
  page.evaluate((text) => {
    const said: boolean[] = ((window as unknown as { __said: boolean[] }).__said = []);
    const before = new Map<Element, string>();
    const look = () => {
      for (const region of Array.from(document.querySelectorAll('[role="status"], [role="alert"], [aria-live]'))) {
        const now = region.textContent ?? "";
        const former = before.get(region);
        if (now.includes(text) && !former?.includes(text)) said.push(former === "");
        before.set(region, now);
      }
    };
    look();
    new MutationObserver(look).observe(document.body, { childList: true, subtree: true, characterData: true });
  }, FOUNDED);
const announcements = (page: Page) => page.evaluate(() => (window as unknown as { __said: boolean[] }).__said);

test("no founding is offered once the page says that it could not be read again, until it is", async ({ page }) => {
  await signIn(page, "two-companies");
  for (const path of ["/", COMPANIES]) {
    await page.goto(path);
    await expect(ways(page).first()).toBeVisible();
    await page.waitForLoadState("networkidle");
    let failing = true;
    await page.route((url) => url.origin === WEB, (route) => (failing && route.request().headers()["x-page-read"] ? route.fulfill({ status: 502, contentType: "text/html", body: "<h1>Bad gateway</h1>" }) : route.fallback()));
    await returned(page);
    await expect(main(page).getByText("La connexion manque. Cette page sera relue dès son retour.")).toBeVisible({ timeout: 10_000 });
    await expect(another(page)).toHaveCount(0);
    failing = false;
    await expect(another(page)).toBeVisible({ timeout: 10_000 });
    await expect(ways(page).first()).toBeVisible();
    await page.unrouteAll({ behavior: "ignoreErrors" });
  }
});

test("founding another company from `/` carries each company shown there, once", async ({ page }) => {
  await signIn(page, "two-companies");
  await expect(ways(page)).toHaveCount(2);
  const asked = openings(page);
  await another(page).click();
  await expect(companyField(page)).toBeEditable();
  expect(asked.map(({ shown }) => shown)).toEqual([[companyOf("two-companies", 0), companyOf("two-companies", 2)]]);
});

test("BP001_AC_03_a_person_with_a_company_founds_a_second_one_from_their_companies_and_finds_both", async ({ page }) => {
  await signIn(page, "none");
  const first = await foundByCall(page, "Kouadio BTP");
  await page.goto(COMPANIES);
  await expect(ways(page)).toHaveText(["Kouadio BTP"]);
  const asked = openings(page);
  await another(page).click();
  // The company just seen is not shown a second time.
  await expect(companyField(page)).toBeEditable();
  expect(asked).toEqual([expect.objectContaining({ shown: [first] })]);
  await expect(anotherThere(page)).toHaveCount(0);
  await companyField(page).fill("Yao Bâtiment");
  await watchAnnouncements(page);
  await create(page).click();

  // Design check V4: the page of the company founded, and the confirmation, once.
  await expect(page.getByText(FOUNDED, { exact: true })).toBeVisible();
  const second = new URL(page.url()).pathname;
  expect(second).toMatch(/^\/companies\/[0-9a-f-]{36}$/);
  expect(second).not.toBe(`/companies/${first}`);
  await page.waitForLoadState("networkidle");
  await push(page, COMPANIES);
  await expect(ways(page)).toHaveText(["Kouadio BTPEspace de travail : Kouadio BTP", "Yao BâtimentEspace de travail : Yao Bâtiment"]);
  for (const [place, address] of [[1, second], [0, `/companies/${first}`]] as const) {
    await ways(page).nth(place).click();
    await expect(page).toHaveURL(address);
    await expect(title(page)).toHaveText("Vue d'ensemble");
    await expect(page.getByText(FOUNDED)).toHaveCount(0);
    await page.goBack();
    await expect(page).toHaveURL(COMPANIES);
    await expect(ways(page)).toHaveCount(2);
  }
  expect(await announcements(page)).toEqual([true]);
});

test("a founding sent again after a lost answer opens its company and is confirmed once", async ({ page }) => {
  await signIn(page, "one");
  await page.goto(COMPANIES);
  await another(page).click();
  await companyField(page).fill("Yao Bâtiment");
  let sent = "";
  await page.route(`${WEB}/bff/founding`, async (route) => {
    sent = (route.request().postDataJSON() as { organizationId: string }).organizationId;
    await route.fetch();
    await route.abort("connectionreset");
  });
  await create(page).click();
  await expect(page.getByText(UNCONFIRMED)).toBeVisible();
  await page.unrouteAll();
  await watchAnnouncements(page);
  await retry(page).click();
  await expect(page).toHaveURL(`/companies/${sent}`);
  await expect(page.getByText(FOUNDED, { exact: true })).toBeVisible();
  await page.waitForLoadState("networkidle");
  await push(page, at(COMPANY));
  await expect(page).toHaveURL(at(COMPANY));
  await expect(page.getByText(FOUNDED).filter({ visible: true })).toHaveCount(0);
  await page.goBack();
  await expect(page).toHaveURL(`/companies/${sent}`);
  await expect(page.getByText(FOUNDED).filter({ visible: true })).toHaveCount(0);
  expect(await announcements(page)).toEqual([true]);
});

test("BP001_AC_25_a_company_founded_since_the_list_was_shown_comes_before_any_form", async ({ page }) => {
  await signIn(page, "none");
  const first = await foundByCall(page, "Kouadio BTP");
  await page.goto(COMPANIES);
  await expect(another(page)).toBeVisible();
  await page.waitForLoadState("networkidle");
  const second = await foundByCall(page, "Yao Bâtiment");
  const asked = openings(page);
  await another(page).click();
  await expect(anotherThere(page)).toBeVisible();
  await expect(ways(page)).toHaveCount(2);
  for (const id of [first, second]) await expect(main(page).locator(`a[href="/companies/${id}"]`)).toHaveCount(1);
  await expect(companyField(page)).toHaveCount(0);
  expect(asked.map(({ shown }) => shown)).toEqual([[first], []]);
});

test("BP001_AC_25_a_company_whose_name_was_not_read_does_not_count_as_shown", async ({ page }) => {
  await signIn(page, "several");
  await page.goto(COMPANIES);
  // The third is listed by its workspace's name.
  await expect(ways(page).nth(2)).toHaveText("Travaux de la rive sud");
  const asked = openings(page);
  await another(page).click();
  await expect.poll(() => asked.map(({ shown }) => shown)).toEqual([[0, 1, 3].map((index) => companyOf("several", index))]);
});

test("the companies shown serve one opening: neither Back, nor another visit, nor a press while they are withheld counts them again", async ({ page }) => {
  await signIn(page, "none");
  const first = await foundByCall(page, "Kouadio BTP");
  await page.goto(COMPANIES);
  await expect(another(page)).toBeVisible();
  await page.waitForLoadState("networkidle");
  const asked = openings(page);
  const last = async () => (await expect.poll(() => asked.length).toBeGreaterThan(0), asked.splice(0).map(({ shown }) => shown));
  await another(page).click();
  await expect(companyField(page)).toBeEditable();
  expect(await last()).toEqual([[first]]);

  await page.goBack();
  await expect(another(page)).toBeVisible();
  await page.goForward();
  await expect(anotherThere(page)).toBeVisible();
  expect((await last()).flat()).toEqual([]);

  // Left, then returned to: the list is away, the choice is still in view.
  await page.goBack();
  await expect(ways(page)).toHaveCount(1);
  await page.waitForLoadState("networkidle");
  const reads = await heldReads(page);
  await returned(page);
  await expect(ways(page)).toHaveCount(0);
  await another(page).click();
  reads.open();
  await expect(page).toHaveURL(FOUNDING);
  await expect(anotherThere(page)).toBeVisible();
  expect((await last()).flat()).toEqual([]);
});

/**
 * The page shows a first person two companies, one of which somebody else founded, who signs in from another tab.
 */
async function sharedThenChanged(page: Page, context: BrowserContext) {
  await signIn(page, "none");
  const shared = await foundByCall(page, "Yao Bâtiment");
  await setFounding({ sharedWith: "one", person: "one" });
  await choose(page, "Se déconnecter");
  await expect(state(page, "signed-out")).toBeVisible();
  await signInNext(page);
  // « / » would open the only company of the second person by itself: their list is where both can choose.
  await page.goto(COMPANIES);
  await expect(ways(page)).toHaveText(["Entreprise de testEspace de travail : Chantier Nord", "Yao BâtimentEspace de travail : Yao Bâtiment"]);
  await page.waitForLoadState("networkidle");
  await setFounding({ person: "none" });
  const change = async () => {
    await context.clearCookies();
    const tab = await context.newPage();
    await signInNext(tab);
    await expect(tab).toHaveURL(`/companies/${shared}`);
    await tab.close();
  };
  return { shared, change };
}

test("another person is shown every company they founded, shared ones included, before any form, once the page is returned to", async ({ page, context }) => {
  const { shared, change } = await sharedThenChanged(page, context);
  const asked = openings(page);
  await change();
  const reads = await heldReads(page);
  await returned(page);
  await expect(ways(page)).toHaveCount(0);
  await another(page).click();
  reads.open();
  await expect(anotherThere(page)).toBeVisible();
  await expect(ways(page)).toHaveText(["Ouvrir Yao Bâtiment"]);
  await expect(ways(page)).toHaveAttribute("href", `/companies/${shared}`);
  await expect(companyField(page)).toHaveCount(0);
  expect(asked[0].shown).toEqual([]);
});

test("an opening that fails keeps nothing of what was shown for the next one, which another person may ask", async ({ page, context }) => {
  const { shared, change } = await sharedThenChanged(page, context);
  const asked = openings(page);
  let failed = false;
  await page.route(`${WEB}/bff/founding/opening`, async (route) => {
    if (failed) return route.continue();
    failed = true;
    await change();
    await route.fulfill({ status: 503 });
  });
  await another(page).click();
  await expect(anotherThere(page)).toBeVisible({ timeout: 15_000 });
  await expect(ways(page)).toHaveAttribute("href", `/companies/${shared}`);
  expect(asked.map(({ shown }) => shown)).toEqual([[companyOf("one"), shared], []]);
});
