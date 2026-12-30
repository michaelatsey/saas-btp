import { type BrowserContext, chromium, expect, type Page } from "@playwright/test";

import { axeDefects, closeMenu, menuCompany, namesHeld, openMenu, ruleDefects, state } from "./checks";
import { send, skipProxy } from "./raw";
import { clippedText, compose, contrast, focusIndicatorRatio, horizontalOverflow, interactive, lineLengths, settled, statusIconRatios, surfaceBehind, targetSizes, textSizes } from "./rules";
import { fromEdge, test } from "./test";

// The page where a person founds their company, on the built server (issue #599, BP-001 TSK-1 and TSK-2,
// ADR-ARCH-090). Each test named after an identifier shows that scenario of acceptance.md.
const WEB = "http://127.0.0.1:3100";
/** The same server without the setting that opens the page (playwright.config.ts). */
const CLOSED = "http://127.0.0.1:3103";
const STUB = "http://127.0.0.1:4010";
const PATH = "/creer-mon-entreprise";

const COMPANY = "Kouadio BTP";
const WORKSPACE = "Siège Abidjan";
const NAMES = [COMPANY, WORKSPACE];
const FOUNDED = "Votre entreprise est créée sur Rocelis.";
const ENTERING = "Ouverture de votre entreprise";
const HAS_ONE = "Vous avez déjà une entreprise sur Rocelis.";
const NO_COMPANY = "Vous n'avez pas encore d'entreprise sur Rocelis.";
const MISSING = "Écrivez le nom de votre entreprise.";
const WORKSPACE_MISSING = "Écrivez le nom sous lequel ranger vos chantiers.";
const TOO_LONG = "Ce nom a 201 caractères. Le maximum est de 200.";
const UNCONFIRMED = "Nous ne savons pas encore si votre entreprise est créée. Renvoyez la même demande : elle ne sera pas créée deux fois.";
const NOT_OPENED = "Cette page n'a pas pu s'ouvrir";
const CONTACT = "Votre numéro de téléphone ou votre adresse e-mail doit d'abord être confirmé. Confirmez-le, puis réessayez : ce que vous avez écrit ici est gardé.";
const INTERRUPTED = "La création de votre entreprise n'est pas terminée. Réessayez dans un instant : ce que vous avez écrit ici est gardé.";
const ENDED = "Votre session est terminée. Connectez-vous à nouveau pour créer votre entreprise. Si vous vous connectez depuis cette page, vous devrez écrire à nouveau son nom.";
const DEFECT = "Votre demande n'a pas été acceptée, et la renvoyer n'y changerait rien. Pour recommencer, rechargez cette page : si votre entreprise existe déjà, elle s'affichera.";
const OTHERS = "Société d'une autre personne";

const PHONE = { width: 390, height: 844 };
const DESKTOP = { width: 1440, height: 900 };
const VIEWPORTS = [
  { size: "phone", viewport: PHONE },
  { size: "desktop", viewport: DESKTOP },
];

const title = (page: Page) => page.getByRole("heading", { level: 1 });
// Next.js keeps the page that was left in the document, hidden: the words of the seen product may be there twice.
const noSite = (page: Page) => page.getByRole("main").getByText("Aucun chantier pour le moment.");
const signedIn = (page: Page) => state(page, "signed-in").filter({ visible: true }).first();

/** The company that the person's own menu names, on a phone once it is open. */
async function expectCompany(page: Page, name: string) {
  await openMenu(page);
  await expect(menuCompany(page).filter({ visible: true })).toContainText(name);
  await closeMenu(page);
}
const button = (page: Page, name: string) => page.getByRole("button", { name, exact: true });
const companyField = (page: Page) => page.getByLabel("Nom de l'entreprise", { exact: true });
const workspaceField = (page: Page) => page.getByLabel("Vos chantiers seront rangés sous", { exact: true });
const create = (page: Page) => button(page, "Créer mon entreprise");
const again = (page: Page) => button(page, "Réessayer");
const another = (page: Page) => button(page, "Créer une autre entreprise");
const ways = (page: Page) => page.getByRole("main").getByRole("link");
const signOut = (page: Page) => button(page, "Se déconnecter").filter({ visible: true });
const seen = (page: Page) => page.locator("[data-seen-product]");
const seenName = (page: Page) => seen(page).locator("[data-menu-company]");
const seenInitials = (page: Page) => seen(page).locator("[data-company-initials]");
/** What is said of a field, by the elements it names. */
const saidOf = (field: ReturnType<typeof companyField>) =>
  field.evaluate((el) => (el.getAttribute("aria-describedby") ?? "").split(" ").map((id) => (id && document.getElementById(id)?.textContent) || "").filter(Boolean));

async function setStub(data: { person?: string; available?: boolean } = {}) {
  expect((await fetch(`${STUB}/__stub/state`, { method: "POST", body: JSON.stringify(data) })).status).toBe(204);
}
/** Changes what the next foundings meet, without forgetting what was founded (e2e/stub-api.mjs). */
async function setFounding(data: { contactConfirmed?: boolean; othersCompany?: string; othersNext?: number }) {
  expect((await fetch(`${STUB}/__stub/founding`, { method: "POST", body: JSON.stringify(data) })).status).toBe(204);
}
test.beforeEach(() => setStub());
test.afterEach(() => setStub());

type Body = { organizationId: string; organizationName: string; workspaceName: string };
const foundings = async () => (await (await fetch(`${STUB}/__stub/foundings`)).json()) as Body[];

async function signIn(page: Page) {
  await page.goto("/");
  await button(page, "Se connecter").click();
  await expect(state(page, "signed-in")).toBeVisible();
  await page.waitForLoadState("networkidle");
}

/** A signed-in person without a company, on the founding page. */
async function openForm(page: Page) {
  await signIn(page);
  await page.goto(PATH);
  await expect(companyField(page)).toBeEditable();
  await page.waitForLoadState("networkidle");
}

async function typeBoth(page: Page) {
  await companyField(page).fill(COMPANY);
  await button(page, "Changer").click();
  await workspaceField(page).fill(WORKSPACE);
}

/** Where a name is in the document as it stands: its texts, its attributes, and what the fields hold. Run in the page. */
const HELD = `(names) => [...(${namesHeld.toString()})(names), ...Array.from(document.querySelectorAll("input")).filter((input) => names.some((name) => input.value.includes(name))).map((input) => "field: " + input.value)]`;
const held = (page: Page) => page.evaluate(([find, names]) => (new Function(`return (${find})`)() as (names: string[]) => string[])(names as string[]), [HELD, NAMES] as const);

/** Leaves the tab and comes back to it, as the browser tells it: what is held in the very task of each. */
const leaveAndReturn = (page: Page) =>
  page.evaluate(
    ([find, names]) => {
      const holds = () => (new Function(`return (${find})`)() as (names: string[]) => string[])(names as string[]);
      Object.defineProperty(document, "visibilityState", { value: "hidden", configurable: true });
      document.dispatchEvent(new Event("visibilitychange"));
      const gone = holds();
      delete (document as { visibilityState?: string }).visibilityState;
      document.dispatchEvent(new Event("visibilitychange"));
      window.dispatchEvent(new Event("focus"));
      return [gone, holds()];
    },
    [HELD, NAMES] as const,
  );

/** What the browser keeps for the application, wherever a page can write. */
const kept = (page: Page) =>
  page.evaluate(async () =>
    JSON.stringify([
      Object.entries(localStorage),
      Object.entries(sessionStorage),
      document.cookie,
      history.state,
      location.href,
      (await indexedDB.databases()).map(({ name }) => name),
      await Promise.all((await caches.keys()).map(async (key) => (await (await caches.open(key)).keys()).map(({ url }) => url))),
    ]),
  );
async function expectNotKept(page: Page) {
  const all = await kept(page);
  for (const name of NAMES) {
    expect(all).not.toContain(name);
    expect(all).not.toContain(encodeURIComponent(name));
  }
}

test("BP001_AC_01_the_company_is_founded_with_its_workspace_and_the_person_enters_it", async ({ page }) => {
  await openForm(page);
  const before = (await foundings()).length;
  await typeBoth(page);
  await expectNotKept(page);
  // Whether the very element that announces the sentence was in the document before it, empty.
  await page.evaluate((text) => {
    const said: boolean[] = ((window as unknown as { __said: boolean[] }).__said = []);
    const empty = new Set<Element>();
    new MutationObserver(() => {
      for (const region of Array.from(document.querySelectorAll('[role="status"]'))) {
        if (region.textContent === "") empty.add(region);
        else if (region.textContent === text && said.length === 0) said.push(empty.has(region));
      }
    }).observe(document.body, { childList: true, subtree: true, characterData: true });
  }, FOUNDED);
  await create(page).click();

  await expect(page).toHaveURL("/");
  await expect(page.getByText(FOUNDED, { exact: true })).toBeVisible();
  expect(await page.evaluate(() => (window as unknown as { __said: boolean[] }).__said)).toEqual([true]);
  await expect(noSite(page)).toBeVisible();
  await expectCompany(page, COMPANY);
  const sent = (await foundings()).slice(before);
  expect(sent).toHaveLength(1);
  expect(sent[0]).toMatchObject({ organizationName: COMPANY, workspaceName: WORKSPACE });
  await expectNotKept(page);

  // Said once: neither after another page, nor after a reload.
  await openMenu(page);
  await page.getByRole("navigation").locator('a[href="/chantiers"]').filter({ visible: true }).click();
  await expect(title(page)).toHaveText("Chantiers");
  await page.goBack();
  await expect(title(page)).toHaveText("Vue d'ensemble");
  await expect(page.getByText(FOUNDED).filter({ visible: true })).toHaveCount(0);
  await page.reload();
  await expect(noSite(page)).toBeVisible();
  await expect(page.getByText(FOUNDED)).toHaveCount(0);
});

test("the opening of the company is announced, once, while its first page is awaited", async ({ page }, { project }) => {
  await openForm(page);
  await typeBoth(page);
  const region = page.locator("[data-founding] main > [role=status]");
  const badge = page.locator("[data-founding] main").getByText(ENTERING, { exact: true }).last();
  let letGo!: () => void;
  const opened = new Promise<void>((resolve) => (letGo = resolve));
  await page.route((url) => url.origin === WEB && url.pathname === "/", async (route) => {
    await opened;
    await route.continue();
  });
  const before = await region.elementHandles();
  const empty = await region.allTextContents();
  await create(page).click();
  await expect(badge).toBeVisible();
  await page.screenshot({ path: `test-results/screens/${project.name}-founding-entering-desktop.png`, animations: "disabled" });

  // The element that announces it was there, empty and rendered, before the form was sent.
  expect(empty).toEqual([""]);
  await expect(region).toHaveText(ENTERING);
  expect(await before[0]!.evaluate((el, text) => el.isConnected && el.textContent === text && (el as Element).checkVisibility(), ENTERING)).toBe(true);
  // A screen reader meets the sentence there alone: the badge that is seen is not read.
  expect((await page.locator("[data-founding]").ariaSnapshot()).split(ENTERING)).toHaveLength(2);
  await expect(page).toHaveURL(PATH);

  letGo();
  await expect(page).toHaveURL("/");
  await expect(page.getByText(FOUNDED, { exact: true })).toBeVisible();
});

test("BP001_AC_02_the_workspace_takes_the_company_name_until_it_is_changed", async ({ page }) => {
  await openForm(page);
  const line = page.getByText("Vos chantiers seront rangés sous");
  await expect(line).toContainText("Vos chantiers seront rangés sous le nom de l'entreprise.");
  await companyField(page).fill("Kouadio");
  await expect(line).toContainText("Vos chantiers seront rangés sous Kouadio.");

  // Its own name, then the company's again: it follows it as before.
  await button(page, "Changer").click();
  await expect(workspaceField(page)).toBeFocused();
  await expect(workspaceField(page)).toHaveValue("Kouadio");
  await workspaceField(page).fill(WORKSPACE);
  await button(page, "Reprendre le nom de l'entreprise").click();
  await expect(button(page, "Changer")).toBeFocused();
  await companyField(page).fill(COMPANY);
  await expect(line).toContainText(`Vos chantiers seront rangés sous ${COMPANY}.`);

  await companyField(page).press("Enter");
  await expect(page.getByText(FOUNDED)).toBeVisible();
  expect((await foundings()).at(-1)).toMatchObject({ organizationName: COMPANY, workspaceName: COMPANY });
});

test("BP001_AC_07_a_company_name_that_is_empty_or_white_space_is_told_missing", async ({ page }) => {
  await openForm(page);
  const before = (await foundings()).length;
  for (const nothing of ["", "   ", "\u00A0\u0085\u3000"]) {
    await companyField(page).fill(nothing);
    await create(page).click();
    await expect(companyField(page)).toBeFocused();
    await expect(companyField(page)).toHaveAttribute("aria-invalid", "true");
    expect(await saidOf(companyField(page))).toEqual([MISSING]);
    await expect(companyField(page)).toHaveValue(nothing);
    // The workspace takes the company's name: one fault, said once.
    await expect(workspaceField(page)).toHaveCount(0);
  }

  // What was typed for the workspace is still there.
  await button(page, "Changer").click();
  await workspaceField(page).fill(WORKSPACE);
  await create(page).click();
  await expect(companyField(page)).toBeFocused();
  await expect(page.getByText(MISSING)).toBeVisible();
  await expect(workspaceField(page)).toHaveValue(WORKSPACE);
  await expect(workspaceField(page)).toHaveAttribute("aria-invalid", "false");
  expect(await foundings()).toHaveLength(before);

  // The message goes with the fault.
  await companyField(page).fill(COMPANY);
  await expect(page.getByText(MISSING)).toHaveCount(0);
});

test("a fault of the company's name does not take the focus from the workspace's field", async ({ page }) => {
  await openForm(page);
  await create(page).click();
  await expect(companyField(page)).toBeFocused();
  await button(page, "Changer").click();
  await expect(workspaceField(page)).toBeFocused();
  await workspaceField(page).pressSequentially(WORKSPACE);
  await expect(workspaceField(page)).toHaveValue(WORKSPACE);
  await expect(companyField(page)).toHaveValue("");
  await expect(page.getByText(MISSING)).toBeVisible();
});

test("BP001_AC_08_a_workspace_name_that_was_cleared_is_told_missing", async ({ page }) => {
  await openForm(page);
  const before = (await foundings()).length;
  await companyField(page).fill(COMPANY);
  await button(page, "Changer").click();
  // The offered name is emptied, and nothing else is typed; then white space alone.
  for (const nothing of ["", "  \t"]) {
    await workspaceField(page).fill(nothing);
    await expect(workspaceField(page)).toHaveValue(nothing);
    await create(page).click();
    await expect(workspaceField(page)).toBeFocused();
    await expect(workspaceField(page)).toHaveAttribute("aria-invalid", "true");
    expect(await saidOf(workspaceField(page))).toContain(WORKSPACE_MISSING);
    await expect(companyField(page)).toHaveValue(COMPANY);
    await expect(companyField(page)).toHaveAttribute("aria-invalid", "false");
  }
  expect(await foundings()).toHaveLength(before);
});

test("BP001_AC_23_a_name_over_200_characters_is_told_too_long_and_at_the_limit_it_is_founded", async ({ page }) => {
  await openForm(page);
  const before = (await foundings()).length;
  // 200 characters of two UTF-16 units each, and white space around.
  const limit = "\u{1F3D7}".repeat(200);

  await companyField(page).fill("a".repeat(179));
  await expect(page.locator("[data-count]")).toHaveCount(0);
  await companyField(page).fill("a".repeat(190));
  await expect(page.locator("[data-count]")).toHaveText("190 / 200");
  await expect(companyField(page)).toHaveAttribute("aria-invalid", "false");

  await companyField(page).fill(` ${limit}a `);
  await create(page).click();
  await expect(companyField(page)).toBeFocused();
  expect(await saidOf(companyField(page))).toEqual([TOO_LONG, "201 / 200"]);
  await expect(companyField(page)).toHaveValue(` ${limit}a `);

  await companyField(page).fill(COMPANY);
  await button(page, "Changer").click();
  await workspaceField(page).fill(`${limit}a`);
  await create(page).click();
  await expect(workspaceField(page)).toBeFocused();
  expect(await saidOf(workspaceField(page))).toContain(TOO_LONG);
  await expect(workspaceField(page)).toHaveValue(`${limit}a`);
  await expect(companyField(page)).toHaveValue(COMPANY);
  expect(await foundings()).toHaveLength(before);

  await companyField(page).fill(` ${limit} `);
  await workspaceField(page).fill(`\u00A0${limit}`);
  await create(page).click();
  await expect(page.getByText(FOUNDED)).toBeVisible();
  // As typed: the API is the one that trims.
  expect((await foundings()).slice(before)).toEqual([expect.objectContaining({ organizationName: ` ${limit} `, workspaceName: `\u00A0${limit}` })]);
});

// The API's own refusal. The page's check answers before it, so the test lets one faulty text pass that check: until
// the founding is sent, `replace` gives a sound name for this very text alone, and is itself again afterwards. The
// test fails if that has no effect: the stub must have received the faulty text, and the browser its 422.
const letPass = (page: Page, text: string) =>
  page.evaluate((faulty) => {
    const [replace, fetched] = [String.prototype.replace, window.fetch];
    String.prototype.replace = function (this: string, ...args: Parameters<string["replace"]>) {
      return String(this) === faulty ? "Nom" : replace.apply(this, args);
    } as typeof replace;
    window.fetch = (input, init) => {
      if (input === "/bff/founding") [String.prototype.replace, window.fetch] = [replace, fetched];
      return fetched(input, init);
    };
  }, text);
const REFUSALS = [
  { id: "BP001_AC_07", name: "a company name missing", field: "organizationName", text: " \u00A0 ", told: MISSING },
  { id: "BP001_AC_07", name: "a workspace name missing", field: "workspaceName", text: " \u00A0 ", told: WORKSPACE_MISSING },
  { id: "BP001_AC_23", name: "a company name too long", field: "organizationName", text: "a".repeat(201), told: TOO_LONG },
  { id: "BP001_AC_23", name: "a workspace name too long", field: "workspaceName", text: "a".repeat(201), told: TOO_LONG },
] as const;
for (const { id, name, field, text, told } of REFUSALS) {
  test(`${id}_refused_by_the_API_${name.replaceAll(" ", "_")}`, async ({ page }) => {
    await openForm(page);
    const typed = { organizationName: COMPANY, workspaceName: WORKSPACE, [field]: text };
    await companyField(page).fill(typed.organizationName);
    await button(page, "Changer").click();
    await workspaceField(page).fill(typed.workspaceName);
    await letPass(page, text);
    const answered = page.waitForResponse(`${WEB}/bff/founding`);
    await create(page).click();

    const answer = await answered;
    expect(answer.status()).toBe(422);
    const message = field === "organizationName" ? "The company name must hold 1 to 200 characters." : "The first workspace name must hold 1 to 200 characters.";
    expect(((await answer.json()) as { errors: object }).errors).toEqual({ [field]: [message] });
    expect((await foundings()).at(-1)).toMatchObject(typed);

    const [wrong, sound] = field === "organizationName" ? [companyField(page), workspaceField(page)] : [workspaceField(page), companyField(page)];
    await expect(wrong).toBeFocused();
    await expect(wrong).toHaveAttribute("aria-invalid", "true");
    expect(await saidOf(wrong)).toContain(told);
    await expect(sound).toHaveAttribute("aria-invalid", "false");
    await expect(companyField(page)).toHaveValue(typed.organizationName);
    await expect(workspaceField(page)).toHaveValue(typed.workspaceName);

    // The names can be corrected, and the same page founds.
    await wrong.fill(field === "organizationName" ? COMPANY : WORKSPACE);
    await create(page).click();
    await expect(page.getByText(FOUNDED)).toBeVisible();
  });
}

test("a founding without an answer keeps both names, unchangeable, and sends the same request again", async ({ page }) => {
  await openForm(page);
  const before = (await foundings()).length;
  await typeBoth(page);
  // The first request founds the company, and its answer is lost; the second one gets an answer that says nothing.
  let requests = 0;
  const bodies: (string | null)[] = [];
  let letGo!: () => void;
  const asked = new Promise<void>((resolve) => (letGo = resolve));
  await page.route(`${WEB}/bff/founding`, async (route) => {
    bodies.push(route.request().postData());
    requests += 1;
    if (requests === 1) {
      await asked;
      await route.fetch();
      return route.abort("connectionreset");
    }
    return requests === 2 ? route.fulfill({ status: 503 }) : route.continue();
  });
  await create(page).click();

  const locked = async () => {
    for (const [field, value] of [[companyField(page), COMPANY], [workspaceField(page), WORKSPACE]] as const) {
      await expect(field).not.toBeEditable();
      await expect(field).toHaveValue(value);
      await field.press("x");
      await expect(field).toHaveValue(value);
    }
    await expect(button(page, "Reprendre le nom de l'entreprise")).toHaveCount(0);
    await expect(button(page, "Changer")).toHaveCount(0);
  };
  // While it is sent: one request, whatever is pressed.
  await expect(create(page)).toHaveAttribute("aria-busy", "true");
  await create(page).click();
  await locked();
  expect(requests).toBe(1);
  letGo();

  for (const sent of [1, 2]) {
    await expect(page.getByText(UNCONFIRMED)).toBeVisible();
    await locked();
    expect(requests).toBe(sent);
    await again(page).click();
  }
  await expect(page.getByText(FOUNDED)).toBeVisible();
  expect(bodies).toEqual([bodies[0], bodies[0], bodies[0]]);
  expect(await foundings()).toHaveLength(before + 2);
  await expectCompany(page, COMPANY);
});

test("a founding without an answer locks the workspace that follows the company's name too", async ({ page }) => {
  await openForm(page);
  await companyField(page).fill(COMPANY);
  await expect(button(page, "Changer")).toBeVisible();
  const bodies: (string | null)[] = [];
  let letGo!: () => void;
  const asked = new Promise<void>((resolve) => (letGo = resolve));
  await page.route(`${WEB}/bff/founding`, async (route) => {
    bodies.push(route.request().postData());
    if (bodies.length > 1) return route.continue();
    await asked;
    await route.abort("connectionreset");
  });
  await create(page).click();
  await expect(create(page)).toHaveAttribute("aria-busy", "true");
  await expect(button(page, "Changer")).toHaveCount(0);
  letGo();
  await expect(page.getByText(UNCONFIRMED)).toBeVisible();
  await expect(button(page, "Changer")).toHaveCount(0);
  await expect(page.getByText(`Vos chantiers seront rangés sous ${COMPANY}.`)).toBeVisible();
  await expect(companyField(page)).not.toBeEditable();
  await again(page).click();
  await expect(page.getByText(FOUNDED)).toBeVisible();
  expect(bodies).toEqual([bodies[0], bodies[0]]);
});

test("a workspace that follows the company's name and is refused alone gets its field, with both names kept", async ({ page }) => {
  await openForm(page);
  await companyField(page).fill(COMPANY);
  // Such an answer needs two names that differ: the workspace's is emptied on the way to the server, whose 422 is the API's.
  await page.route(`${WEB}/bff/founding`, (route) => route.continue({ postData: JSON.stringify({ ...(route.request().postDataJSON() as object), workspaceName: " " }) }), { times: 1 });
  const answered = page.waitForResponse(`${WEB}/bff/founding`);
  await create(page).click();
  const answer = await answered;
  expect(answer.status()).toBe(422);
  expect(Object.keys(((await answer.json()) as { errors: object }).errors)).toEqual(["workspaceName"]);
  await expect(workspaceField(page)).toBeFocused();
  await expect(workspaceField(page)).toHaveValue(COMPANY);
  await expect(workspaceField(page)).toHaveAttribute("aria-invalid", "true");
  // The page sent a sound name: it does not say what it cannot know.
  expect(await saidOf(workspaceField(page))).toContain("Ce nom n'est pas accepté. Corrigez-le, puis réessayez.");
  await expect(companyField(page)).toHaveValue(COMPANY);
  await expect(companyField(page)).toHaveAttribute("aria-invalid", "false");
});

test("BP001_AC_23_refused_by_the_API_for_both_names_the_company_name_alone_is_told", async ({ page }) => {
  await openForm(page);
  const long = "a".repeat(201);
  await companyField(page).fill(long);
  await letPass(page, long);
  const answered = page.waitForResponse(`${WEB}/bff/founding`);
  await create(page).click();
  const answer = await answered;
  expect(answer.status()).toBe(422);
  expect(Object.keys(((await answer.json()) as { errors: object }).errors)).toEqual(["organizationName", "workspaceName"]);
  await expect(companyField(page)).toBeFocused();
  expect(await saidOf(companyField(page))).toEqual([TOO_LONG, "201 / 200"]);
  await expect(companyField(page)).toHaveValue(long);
  await expect(workspaceField(page)).toHaveCount(0);
});

/** Another tab of the same person founds `name` with the reference that both have. */
async function foundElsewhere(context: BrowserContext, name: string) {
  const tab = await context.newPage();
  await tab.goto(PATH);
  await companyField(tab).fill(name);
  await create(tab).click();
  await expect(tab.getByText(FOUNDED)).toBeVisible();
  await tab.close();
}

test("a company founded before under another name is told as it is, without a confirmation", async ({ page, context }) => {
  await openForm(page);
  await companyField(page).fill(COMPANY);
  await foundElsewhere(context, "Yao Bâtiment");
  await create(page).click();
  await expect(title(page)).toHaveText(HAS_ONE);
  await expect(page.getByText("Une demande précédente a créé Yao Bâtiment. Kouadio BTP n'a pas été créée.")).toBeVisible();
  await expect(page.getByText(FOUNDED)).toHaveCount(0);
  await expect(companyField(page)).toHaveCount(0);
  // Still told to a person who looked elsewhere first.
  expect(await leaveAndReturn(page)).toEqual([[], []]);
  await expect(page.getByText("Une demande précédente a créé Yao Bâtiment. Kouadio BTP n'a pas été créée.")).toBeVisible();
  // With every other company that the account has by then.
  await foundByCall(page, "Travaux de la rive sud");
  await leaveAndReturn(page);
  const links = page.getByRole("main").getByRole("link");
  await expect(links).toHaveCount(2);
  expect((await links.allTextContents()).sort()).toEqual(["Ouvrir Travaux de la rive sud", "Ouvrir Yao Bâtiment"]);
  for (const link of await links.all()) await expect(link).toHaveAttribute("href", "/");
  await expect(page.getByText("Une demande précédente a créé Yao Bâtiment. Kouadio BTP n'a pas été créée.")).toBeVisible();
  await expect(page.locator("main input")).toHaveCount(0);
  await links.filter({ hasText: "Yao Bâtiment" }).click();
  await expect(page).toHaveURL("/");
  await expect(signedIn(page)).toBeVisible();
  await expect(page.getByText(FOUNDED)).toHaveCount(0);
});

test("a company founded before under the same name, but for the white space around, is confirmed", async ({ page, context }) => {
  await openForm(page);
  await companyField(page).fill(`  ${COMPANY}\u00A0`);
  await foundElsewhere(context, COMPANY);
  await create(page).click();
  await expect(page.getByText(FOUNDED)).toBeVisible();
  await expect(page).toHaveURL("/");
});

/** The reference that the person's open form has. */
const outstanding = (page: Page) =>
  page.evaluate(async () => {
    const { author } = (await (await fetch("/bff/founding/author")).json()) as { author: string };
    const opening = await fetch("/bff/founding/opening", { method: "POST", headers: { "X-CSRF": "1", "Content-Type": "application/json" }, body: JSON.stringify({ author, shown: [] }) });
    return ((await opening.json()) as { reference: string }).reference;
  });

/** Counts the requests that the page sends to found a company, and those that open a founding. */
function counted(page: Page) {
  const sent = { foundings: 0, openings: 0 };
  page.on("request", (request) => {
    if (request.url() === `${WEB}/bff/founding`) sent.foundings += 1;
    if (request.url() === `${WEB}/bff/founding/opening`) sent.openings += 1;
  });
  return sent;
}

/** Both names are in their fields, which cannot be changed. */
async function expectLocked(page: Page) {
  for (const [field, value] of [[companyField(page), COMPANY], [workspaceField(page), WORKSPACE]] as const) {
    await expect(field).not.toBeEditable();
    await expect(field).toHaveValue(value);
  }
}

/** Nothing on the form sends a founding any more, Enter in a field included. */
async function expectNothingSent(page: Page, act: () => Promise<void>) {
  const sent = counted(page);
  await act();
  await companyField(page).press("Enter");
  await workspaceField(page).press("Enter");
  await expect(create(page)).toHaveCount(0);
  await expect(again(page)).toHaveCount(0);
  // Longer than the first of the delays after which a request could go again.
  await page.waitForTimeout(2500);
  expect(sent.foundings).toBe(0);
}

test("BP001_AC_25_two_pages_two_names_one_company_and_a_second_one_only_by_choice", async ({ page, context }) => {
  await openForm(page);
  await companyField(page).fill(COMPANY);
  await foundElsewhere(context, "Yao Bâtiment");
  const before = (await foundings()).length;
  await create(page).click();
  await expect(page.getByText("Une demande précédente a créé Yao Bâtiment. Kouadio BTP n'a pas été créée.")).toBeVisible();
  await expect(ways(page)).toHaveText(["Ouvrir Yao Bâtiment"]);
  expect(await foundings()).toHaveLength(before + 1);

  // From the choice: an empty form, for another founding.
  await another(page).click();
  await expect(companyField(page)).toBeEditable();
  await expect(companyField(page)).toHaveValue("");
  await expect(title(page)).toBeFocused();
  expect(await foundings()).toHaveLength(before + 1);
  await companyField(page).fill("Kouadio Maintenance");
  await create(page).click();
  await expect(page.getByText(FOUNDED)).toBeVisible();
  const [first, second] = (await foundings()).slice(before);
  expect(second.organizationId).not.toBe(first.organizationId);
  await page.goto(PATH);
  await expect(ways(page)).toHaveCount(2);
  expect((await ways(page).allTextContents()).sort()).toEqual(["Ouvrir Kouadio Maintenance", "Ouvrir Yao Bâtiment"]);
});

test("BP001_AC_25_a_name_that_differs_by_its_white_space_only_is_not_told", async ({ page, context }) => {
  await openForm(page);
  await companyField(page).fill(`\u3000${COMPANY} `);
  await foundElsewhere(context, COMPANY);
  await create(page).click();
  await expect(page).toHaveURL("/");
  await expect(page.getByText(FOUNDED)).toBeVisible();
  await expect(page.getByText("Une demande précédente")).toHaveCount(0);
});

test("BP001_AC_25_a_company_whose_founding_was_believed_lost_is_shown_before_any_form", async ({ page }) => {
  await openForm(page);
  await companyField(page).fill(COMPANY);
  await page.route(`${WEB}/bff/founding`, async (route) => {
    await route.fetch();
    await route.abort("connectionreset");
  });
  await create(page).click();
  await expect(page.getByText(UNCONFIRMED)).toBeVisible();
  await page.unrouteAll();
  await page.reload();
  await expect(title(page)).toHaveText(HAS_ONE);
  await expect(ways(page)).toHaveText([`Ouvrir ${COMPANY}`]);
  await expect(page.locator("main input")).toHaveCount(0);
  await expect(another(page)).toBeVisible();
});

test("BP001_AC_25_every_company_not_shown_comes_before_a_form_and_before_another_founding", async ({ page }) => {
  await signIn(page);
  await foundByCall(page, COMPANY);
  await foundByCall(page, "Yao Bâtiment");
  // A higher reference, unused.
  const next = await page.evaluate(async () => {
    const post = async (body: object) =>
      (await (await fetch("/bff/founding/opening", { method: "POST", headers: { "X-CSRF": "1", "Content-Type": "application/json" }, body: JSON.stringify(body) })).json()) as { reference?: string; organizations?: { id: string }[] };
    const { author } = (await (await fetch("/bff/founding/author")).json()) as { author: string };
    const { organizations } = await post({ author, shown: [] });
    return post({ author, shown: organizations!.map(({ id }) => id) });
  });
  expect(next.reference).toBeTruthy();
  const before = (await foundings()).length;
  const sent = counted(page);
  await page.goto(PATH);
  await expect(ways(page)).toHaveCount(2);
  expect((await ways(page).allTextContents()).sort()).toEqual([`Ouvrir ${COMPANY}`, "Ouvrir Yao Bâtiment"]);
  await expect(page.locator("main input")).toHaveCount(0);
  await page.waitForLoadState("networkidle");
  expect(sent.foundings).toBe(0);

  // One more, founded between what is displayed and the choice: it is shown first, with the others.
  await foundByCall(page, "Travaux de la rive sud");
  await another(page).click();
  await expect(ways(page)).toHaveCount(3);
  await expect(ways(page).filter({ hasText: "Travaux de la rive sud" })).toBeVisible();
  await expect(page.locator("main input")).toHaveCount(0);
  await page.waitForLoadState("networkidle");
  expect(await foundings()).toHaveLength(before + 1);
  // The test's own.
  expect(sent.foundings).toBe(1);
  await another(page).click();
  await expect(companyField(page)).toBeEditable();
  expect(sent.foundings).toBe(1);
});

/** The page's reference is someone else's company, and the person has founded one of their own under the next. */
async function refusedWithACompany(page: Page, context: BrowserContext) {
  await openForm(page);
  await typeBoth(page);
  await setFounding({ othersCompany: await outstanding(page) });
  await foundElsewhere(context, "Yao Bâtiment");
}

test("BP001_AC_25_after_a_409_a_company_not_shown_is_shown_and_nothing_is_founded_before_the_choice", async ({ page, context }) => {
  await refusedWithACompany(page, context);
  const before = (await foundings()).length;
  await create(page).click();
  await expect(title(page)).toHaveText(HAS_ONE);
  await expect(ways(page)).toHaveText(["Ouvrir Yao Bâtiment"]);
  await expect(page.getByText("Une demande précédente")).toHaveCount(0);
  await expect(page.locator("main input")).toHaveCount(0);
  expect(await held(page)).toEqual([]);
  await page.waitForTimeout(2500);
  expect(await foundings()).toHaveLength(before + 1);

  // The names typed are there again, and can be changed: it is another founding.
  await another(page).click();
  await expect(companyField(page)).toBeEditable();
  await expect(companyField(page)).toHaveValue(COMPANY);
  await expect(workspaceField(page)).toHaveValue(WORKSPACE);
  expect(await foundings()).toHaveLength(before + 1);
  await create(page).click();
  await expect(page.getByText(FOUNDED)).toBeVisible();
  expect(await foundings()).toHaveLength(before + 2);
});

/** From now on this browser is another person, who has founded `name`; the page is not told. */
async function becomes(context: BrowserContext, name: string) {
  await context.clearCookies();
  await setStub({ person: "port" });
  const tab = await context.newPage();
  await signIn(tab);
  await foundByCall(tab, name);
  await tab.close();
}

test("after a 409, the names typed are not there for another person who has a company", async ({ page, context }) => {
  await refusedWithACompany(page, context);
  // The opening made after the one that follows the 409 is held until the other person is signed in.
  let letGo!: () => void;
  const changed = new Promise<void>((resolve) => (letGo = resolve));
  let authors = 0;
  await page.route(`${WEB}/bff/founding/author`, async (route) => {
    authors += 1;
    await changed;
    await route.continue();
  });
  await create(page).click();
  await expect.poll(() => authors).toBe(1);
  await becomes(context, "Société du Port");
  const before = (await foundings()).length;
  letGo();
  await expect(ways(page)).toHaveText(["Ouvrir Société du Port"]);
  expect(await held(page)).toEqual([]);
  await expect(page.getByText("n'a pas été créée")).toHaveCount(0);
  await another(page).click();
  await expect(companyField(page)).toBeEditable();
  await expect(companyField(page)).toHaveValue("");
  await expect(workspaceField(page)).toHaveCount(0);
  expect(await held(page)).toEqual([]);
  expect(await foundings()).toHaveLength(before);
});

test("the choice to found another is the person's who was shown the companies, not the next one's", async ({ page, context }) => {
  await signIn(page);
  await foundByCall(page, COMPANY);
  await page.goto(PATH);
  await expect(ways(page)).toHaveText([`Ouvrir ${COMPANY}`]);
  await becomes(context, "Société du Port");
  const before = (await foundings()).length;
  const sent = counted(page);
  const openings: { shown: string[] }[] = [];
  page.on("request", (request) => void (request.url() === `${WEB}/bff/founding/opening` && openings.push(request.postDataJSON() as { shown: string[] })));
  // Without the tab being left: nothing else tells the page of the change.
  await another(page).click();
  await expect(ways(page)).toHaveText(["Ouvrir Société du Port"]);
  expect(openings.map(({ shown }) => shown)).toEqual([[]]);
  await expect(page.locator("main input")).toHaveCount(0);
  await another(page).click();
  await expect(companyField(page)).toBeEditable();
  await page.waitForLoadState("networkidle");
  expect(await foundings()).toHaveLength(before);
  expect(sent.foundings).toBe(0);
});

test("BP001_AC_21_a_409_is_followed_by_the_next_reference_and_nothing_is_told_of_the_other_company", async ({ page }) => {
  await openForm(page);
  await typeBoth(page);
  const refused = await outstanding(page);
  await setFounding({ othersCompany: refused });
  const before = (await foundings()).length;
  const opened = page.waitForResponse(`${WEB}/bff/founding/opening`);
  await create(page).click();
  const opening = await opened;
  expect(opening.request().postDataJSON()).toMatchObject({ shown: [], follows: refused });
  const { reference } = (await opening.json()) as { reference: string };
  await expect(page.getByText(FOUNDED)).toBeVisible();
  await expect(page.getByText(OTHERS)).toHaveCount(0);
  const sent = (await foundings()).slice(before);
  expect(reference).not.toBe(refused);
  expect(sent.map(({ organizationId }) => organizationId)).toEqual([refused, reference]);
  for (const body of sent) expect(body).toMatchObject({ organizationName: COMPANY, workspaceName: WORKSPACE });
  await expectCompany(page, COMPANY);
});

test("BP001_AC_21_a_422_on_the_reference_is_told_and_not_sent_again", async ({ page }) => {
  await openForm(page);
  await typeBoth(page);
  // A reference that is not the person's, put in on the way to the server, whose 422 is the API's.
  await page.route(`${WEB}/bff/founding`, (route) =>
    route.continue({ postData: JSON.stringify({ ...(route.request().postDataJSON() as object), organizationId: "01890a5d-ac96-774b-bcce-b302099a8057" }) }),
  );
  const answered = page.waitForResponse(`${WEB}/bff/founding`);
  await create(page).click();
  const answer = await answered;
  expect(answer.status()).toBe(422);
  expect(Object.keys(((await answer.json()) as { errors: object }).errors)).toEqual(["organizationId"]);
  await expectNothingSent(page, () => expect(page.getByText(DEFECT)).toBeVisible());
  await expectLocked(page);
});

test("BP001_AC_21_each_409_is_followed_by_the_reference_just_after_however_many", async ({ page, context }) => {
  await openForm(page);
  await typeBoth(page);
  await setFounding({ othersCompany: await outstanding(page), othersNext: 4 });
  // Another page of the person goes through the five, and founds under the sixth.
  const start = (await foundings()).length;
  await foundElsewhere(context, "Yao Bâtiment");
  const references = (await foundings()).slice(start).map(({ organizationId }) => organizationId);
  expect(new Set(references).size).toBe(6);

  // This one meets the same five, then the company, which is shown; nothing is sent under its reference.
  await create(page).click();
  await expect(ways(page)).toHaveText(["Ouvrir Yao Bâtiment"]);
  await page.waitForLoadState("networkidle");
  expect((await foundings()).slice(start + 6).map(({ organizationId }) => organizationId)).toEqual(references.slice(0, 5));
});

test("BP001_AC_21_a_409_after_the_choice_to_found_another_shows_the_same_company_no_second_time", async ({ page }) => {
  await signIn(page);
  await foundByCall(page, "Yao Bâtiment");
  await page.goto(PATH);
  await another(page).click();
  await typeBoth(page);
  // The reference that the form has, after the company shown.
  const shown = await page.evaluate(async () => {
    const post = async (body: object) =>
      (await (await fetch("/bff/founding/opening", { method: "POST", headers: { "X-CSRF": "1", "Content-Type": "application/json" }, body: JSON.stringify(body) })).json()) as { reference: string; organizations: { id: string }[] };
    const { author } = (await (await fetch("/bff/founding/author")).json()) as { author: string };
    const ids = (await post({ author, shown: [] })).organizations.map(({ id }) => id);
    return { ids, reference: (await post({ author, shown: ids })).reference };
  });
  await setFounding({ othersCompany: shown.reference });
  const opened = page.waitForRequest(`${WEB}/bff/founding/opening`);
  await create(page).click();
  expect((await opened).postDataJSON()).toMatchObject({ shown: shown.ids, follows: shown.reference });
  await expect(page).toHaveURL("/");
  await expect(page.getByText(FOUNDED)).toBeVisible();
  expect((await foundings()).at(-1)).toMatchObject({ organizationName: COMPANY, workspaceName: WORKSPACE });
});

test("a refusal whose body is lost on the way is told and not sent again", async ({ page }) => {
  await openForm(page);
  await typeBoth(page);
  await page.route(`${WEB}/bff/founding`, (route) => route.continue({ url: `${STUB}/__stub/cut` }));
  // Playwright gives the address it was sent on to.
  const answered = page.waitForResponse((response) => response.status() === 422);
  await create(page).click();
  await answered;
  await page.unrouteAll();
  // Said well before the 35 s after which an answer is given up: the body did end, cut.
  await expectNothingSent(page, () => expect(page.getByText(DEFECT)).toBeVisible());
  await expectLocked(page);
});

test("the company that the person has is the main action, and another one comes second", async ({ page }) => {
  await signIn(page);
  await foundByCall(page, COMPANY);
  await page.goto(PATH);
  await expect(ways(page)).toHaveCount(1);
  await page.mouse.move(0, 0);
  await settled(page);
  const primary = await page.evaluate(() => {
    const probe = document.body.appendChild(document.createElement("div"));
    probe.style.backgroundColor = "var(--primary)";
    const colour = getComputedStyle(probe).backgroundColor;
    probe.remove();
    return colour;
  });
  await expect(ways(page)).toHaveCSS("background-color", primary);
  await expect(another(page)).not.toHaveCSS("background-color", primary);
});

test("a 409 that gives no other reference ends, and the person asks again", async ({ page }) => {
  await openForm(page);
  await typeBoth(page);
  const sent = counted(page);
  await page.route(`${WEB}/bff/founding`, (route) => route.fulfill({ status: 409 }));
  await create(page).click();
  await expect(page.getByText(INTERRUPTED)).toBeVisible();
  await expectLocked(page);
  expect(sent).toEqual({ foundings: 3, openings: 3 });
  await page.unrouteAll();
  await again(page).click();
  await expect(page.getByText(FOUNDED)).toBeVisible();
  expect(sent).toEqual({ foundings: 4, openings: 4 });
});

test("an opening that fails after a 409 is alone asked again, until it gives a reference", async ({ page }) => {
  await openForm(page);
  await typeBoth(page);
  await setFounding({ othersCompany: await outstanding(page) });
  const sent = counted(page);
  await page.route(`${WEB}/bff/founding/opening`, (route) => route.abort());
  await create(page).click();
  for (const openings of [1, 2]) {
    await expect(page.getByText(INTERRUPTED)).toBeVisible();
    await expectLocked(page);
    expect(sent).toEqual({ foundings: 1, openings });
    if (openings === 1) await again(page).click();
    await expect.poll(() => sent.openings).toBe(2);
  }
  await page.unrouteAll();
  await again(page).click();
  await expect(page.getByText(FOUNDED)).toBeVisible();
  expect(sent).toEqual({ foundings: 2, openings: 3 });
});

test("BP001_AC_09_a_contact_to_confirm_is_told_with_both_names_kept_and_the_same_request_founds", async ({ page }) => {
  await openForm(page);
  await typeBoth(page);
  await setFounding({ contactConfirmed: false });
  const before = (await foundings()).length;
  await create(page).click();
  await expect(page.getByText(CONTACT)).toBeVisible();
  await expectLocked(page);
  await page.waitForTimeout(2500);
  expect(await foundings()).toHaveLength(before + 1);
  await setFounding({ contactConfirmed: true });
  await again(page).click();
  await expect(page.getByText(FOUNDED)).toBeVisible();
  const [first, second, ...more] = (await foundings()).slice(before);
  expect(more).toEqual([]);
  expect({ ...second, replacementId: "" }).toEqual({ ...first, replacementId: "" });
});

test("a session that is over is told with the way to sign in, and nothing is sent any more", async ({ page }) => {
  await openForm(page);
  await typeBoth(page);
  expect((await fetch(`${STUB}/__stub/end-sessions`, { method: "POST" })).status).toBe(204);
  const answered = page.waitForResponse(`${WEB}/bff/founding`);
  await create(page).click();
  expect((await answered).status()).toBe(401);
  await expectNothingSent(page, () => expect(page.getByText(ENDED)).toBeVisible());
  await expectLocked(page);
  // The way to sign in works, and the name is typed again.
  await button(page, "Se connecter").click();
  await expect(page).toHaveURL("/");
  await expect(signedIn(page)).toBeVisible();
  await page.waitForLoadState("networkidle");
  await page.goto(PATH);
  await expect(companyField(page)).toHaveValue("");
});

test("a session found over by the opening that follows a 409 is told the same way", async ({ page }) => {
  await openForm(page);
  await typeBoth(page);
  await setFounding({ othersCompany: await outstanding(page) });
  await page.route(`${WEB}/bff/founding/opening`, (route) => route.fulfill({ status: 401 }));
  await create(page).click();
  await expect(page.getByText(ENDED)).toBeVisible();
  await expect(button(page, "Se connecter")).toBeVisible();
  await expect(again(page)).toHaveCount(0);
});

for (const path of ["/bff/founding", "/bff/founding/opening"]) {
  test(`the server's answer to another author, of ${path}, erases both names and sends nothing`, async ({ page }) => {
    await openForm(page);
    await typeBoth(page);
    if (path !== "/bff/founding") await setFounding({ othersCompany: await outstanding(page) });
    const sent = counted(page);
    await page.route(`${WEB}${path}`, (route) => route.fulfill({ status: 412 }), { times: 1 });
    await create(page).click();
    await expect(companyField(page)).toHaveValue("");
    await expect(companyField(page)).toBeEditable();
    await expect(workspaceField(page)).toHaveCount(0);
    expect(await held(page)).toEqual([]);
    await page.waitForLoadState("networkidle");
    expect(sent.foundings).toBe(1);
  });
}

test("a request that is not accepted is told and not sent again", async ({ page }) => {
  await openForm(page);
  await typeBoth(page);
  await page.route(`${WEB}/bff/founding`, (route) => route.fulfill({ status: 400 }));
  await create(page).click();
  await expectNothingSent(page, () => expect(page.getByText(DEFECT)).toBeVisible());
  await expectLocked(page);
});

test("an opening that fails shows no form, and is asked again by itself and with the button", async ({ page }) => {
  await signIn(page);
  let answer: "fail" | "real" = "fail";
  let asked = 0;
  await page.route(`${WEB}/bff/founding/opening`, (route) => {
    asked += 1;
    return answer === "fail" ? route.fulfill({ status: 503 }) : route.continue();
  });
  await page.goto(PATH);
  await expect(title(page)).toHaveText(NOT_OPENED);
  await expect(page.locator("main input")).toHaveCount(0);
  const first = asked;
  // By itself, 2 s then 4 s after.
  await expect.poll(() => asked, { timeout: 10_000 }).toBeGreaterThanOrEqual(first + 2);
  await expect(page.locator("main input")).toHaveCount(0);
  // At once: the next one by itself would come 8 s later.
  answer = "real";
  const pressed = Date.now();
  await again(page).focus();
  await page.keyboard.press("Enter");
  await expect(companyField(page)).toBeEditable({ timeout: 4000 });
  expect(Date.now() - pressed).toBeLessThan(4000);
  // The button is gone: the focus is on the title of what came, and the next one is the field.
  await expect(title(page)).toBeFocused();
  await page.keyboard.press("Tab");
  await expect(companyField(page)).toBeFocused();
});

test("an opening that finds the session over says so", async ({ page }) => {
  await signIn(page);
  await page.route(`${WEB}/bff/founding/author`, (route) => route.fulfill({ status: 401 }));
  await page.goto(PATH);
  await expect(page.locator("[data-session-ended]").filter({ visible: true })).toBeVisible();
  await expect(page.locator("main input")).toHaveCount(0);

  // It is asked again by itself, and at once with the button: this tab was never left.
  let refused = 0;
  await page.unrouteAll();
  await page.route(`${WEB}/bff/founding/opening`, (route) => ((refused += 1) <= 2 ? route.fulfill({ status: refused === 1 ? 401 : 503 }) : route.continue()));
  await expect.poll(() => refused, { timeout: 10_000 }).toBe(2);
  await expect(page.locator("[data-session-ended]").filter({ visible: true })).toBeVisible();
  await again(page).click();
  await expect(companyField(page)).toBeEditable({ timeout: 3500 });
  await expect(title(page)).toBeFocused();

  // Signed in again from another tab, the person comes back to this one.
  await page.unrouteAll();
  await page.route(`${WEB}/bff/founding/author`, (route) => route.fulfill({ status: 401 }));
  await page.reload();
  await expect(page.locator("[data-session-ended]").filter({ visible: true })).toBeVisible();
  await page.unrouteAll();
  await leaveAndReturn(page);
  await expect(companyField(page)).toBeEditable();
});

test("an opening under way when the tab is left is given up, and its answer never shown", async ({ page }) => {
  await signIn(page);
  let letGo!: () => void;
  const later = new Promise<void>((resolve) => (letGo = resolve));
  let asked = 0;
  await page.route(`${WEB}/bff/founding/opening`, async (route) => {
    asked += 1;
    if (asked > 1) return route.continue();
    await later;
    // What the former person of this tab had.
    await route.fulfill({ json: { organizations: [{ id: "01890a5d-ac96-774b-bcce-b302099a8057", name: COMPANY }] } }).catch(() => {});
  });
  await page.goto(PATH);
  await expect.poll(() => asked).toBe(1);
  await leaveAndReturn(page);
  await expect(companyField(page)).toBeEditable();
  letGo();
  await page.waitForLoadState("networkidle");
  await expect(companyField(page)).toBeEditable();
  expect(await held(page)).toEqual([]);
});

test("the opening is asked again in a browser without AbortSignal.any", async ({ page }) => {
  await signIn(page);
  await page.addInitScript(() => delete (AbortSignal as { any?: unknown }).any);
  let asked = 0;
  await page.route(`${WEB}/bff/founding/opening`, (route) => ((asked += 1) <= 2 ? route.fulfill({ status: 503 }) : route.continue()));
  await page.goto(PATH);
  await expect(title(page)).toHaveText(NOT_OPENED);
  await expect.poll(() => asked).toBe(2);
  await again(page).click();
  await expect(companyField(page)).toBeEditable({ timeout: 3500 });
});

/** Founds a company by the web application's own routes, after those already shown. */
const foundByCall = (page: Page, name: string) =>
  page.evaluate(async (organizationName) => {
    const post = async (path: string, body: object) =>
      (await (await fetch(path, { method: "POST", headers: { "X-CSRF": "1", "Content-Type": "application/json" }, body: JSON.stringify(body) })).json()) as Record<string, never>;
    const { author } = (await (await fetch("/bff/founding/author")).json()) as { author: string };
    let opening = await post("/bff/founding/opening", { author, shown: [] });
    if (opening.organizations) opening = await post("/bff/founding/opening", { author, shown: (opening.organizations as { id: string }[]).map(({ id }) => id) });
    await post("/bff/founding", { author, organizationId: opening.reference, organizationName, workspaceName: organizationName });
  }, name);

test("the companies of the account come before any form, with the way in, and only from a read made since the return", async ({ page }) => {
  await signIn(page);
  await foundByCall(page, COMPANY);
  await page.goto(PATH);
  await expect(title(page)).toHaveText(HAS_ONE);
  const links = page.getByRole("main").getByRole("link");
  await expect(links).toHaveText([`Ouvrir ${COMPANY}`]);
  await expect(page.locator("main input")).toHaveCount(0);

  await foundByCall(page, "Yao Bâtiment");
  await page.reload();
  await expect(title(page)).toHaveText("Vous avez déjà des entreprises sur Rocelis.");
  await expect(links).toHaveText([/^Ouvrir /, /^Ouvrir /]);
  expect((await links.allTextContents()).sort()).toEqual([`Ouvrir ${COMPANY}`, "Ouvrir Yao Bâtiment"]);
  for (const link of await links.all()) await expect(link).toHaveAttribute("href", "/");

  // The person leaves the tab, and comes back.
  expect(await leaveAndReturn(page)).toEqual([[], []]);
  await expect(links).toHaveCount(2);

  await links.first().click();
  await expect(page).toHaveURL("/");
  await expect(signedIn(page)).toBeVisible();
});

test("without its setting the page is not found, by the proxy and by the page itself", async ({ page }) => {
  for (const path of [PATH, `${PATH}?x=1`]) {
    const answer = await fetch(`${CLOSED}${path}`);
    expect(answer.status, path).toBe(404);
    expect(await answer.text()).not.toContain("Comment s'appelle");
  }
  await page.goto(`${CLOSED}${PATH}`);
  const closed = await page.locator("body").innerText();
  await page.goto(`${CLOSED}/une-adresse-inconnue`);
  expect(closed).toBe(await page.locator("body").innerText());

  // A request that skipped the proxy: the page answers the same by itself.
  await page.setExtraHTTPHeaders(skipProxy());
  await page.goto(`${CLOSED}${PATH}`);
  await expect(page.locator("body")).toContainText("404");
  await expect(page.locator("[data-founding], input")).toHaveCount(0);

  // The server of the other tests, whose setting opens it.
  expect((await send({ path: PATH })).status).toBe(200);
});

test("a reload, Back then Forward, and another page of the application and back bring neither name back", async ({ page }) => {
  await openForm(page);
  const empty = async (how: string) => {
    await expect(companyField(page), how).toBeEditable();
    await expect(companyField(page), how).toHaveValue("");
    expect(await held(page), how).toEqual([]);
    await expect(seenName(page), how).toHaveText("Votre entreprise");
    await expectNotKept(page);
  };
  await typeBoth(page);
  expect((await held(page)).length).toBeGreaterThan(3);
  await page.reload();
  await empty("a reload");

  await typeBoth(page);
  await page.goBack();
  await expect(page).toHaveURL("/");
  expect(await held(page)).toEqual([]);
  await page.goForward();
  await empty("Back then Forward");

  // Next.js keeps the page left in the document, hidden: the names are gone from it as soon as it is left.
  await typeBoth(page);
  await page.evaluate(() => (window as unknown as { next: { router: { push: (path: string) => void } } }).next.router.push("/mes-entreprises"));
  await expect(page).toHaveURL("/mes-entreprises");
  await expect(title(page).filter({ visible: true })).toHaveText(NO_COMPANY);
  await expect(page.locator("[data-founding]"), "the page left is kept, or this shows nothing").toHaveCount(1);
  expect(await held(page)).toEqual([]);
  await page.goBack();
  await expect(page).toHaveURL(PATH);
  expect(await held(page)).toEqual([]);
  await empty("another page of the application and back");
  // That page, kept hidden, is one without the product's menu: the menu seen here stays.
  await expect(seenName(page)).toBeVisible();
  await expect(seen(page).getByText("Vue d'ensemble").last()).toBeVisible();
});

test("the server's answer to a founding, held until the page is left, is not found on it afterwards", async ({ page }) => {
  await openForm(page);
  await companyField(page).fill(COMPANY);
  // The server's own answer, 503, which founds nothing: the page would say that the company is not confirmed.
  expect((await fetch(`${STUB}/__stub/state`, { method: "POST", body: JSON.stringify({ foundingRefused: true }) })).status).toBe(204);
  let letGo!: () => void;
  const left = new Promise<void>((resolve) => (letGo = resolve));
  let answered = 0;
  await page.route(`${WEB}/bff/founding`, async (route) => {
    const response = await route.fetch();
    answered = response.status();
    await left;
    await route.fulfill({ response }).catch(() => {});
  });
  await create(page).click();
  await expect.poll(() => answered).toBe(503);
  await page.evaluate(() => (window as unknown as { next: { router: { push: (path: string) => void } } }).next.router.push("/mes-entreprises"));
  await expect(title(page).filter({ visible: true })).toHaveText(NO_COMPANY);
  expect(await held(page)).toEqual([]);
  letGo();
  await page.waitForLoadState("networkidle");
  expect(await held(page)).toEqual([]);
  await page.goBack();
  await expect(companyField(page)).toBeEditable();
  await expect(companyField(page)).toHaveValue("");
  await expect(create(page)).toBeVisible();
  await expect(page.getByText(UNCONFIRMED)).toHaveCount(0);
  expect(await held(page)).toEqual([]);
});

test("an answer that comes once the page is left changes nothing", async ({ page }) => {
  await openForm(page);
  await companyField(page).fill(COMPANY);
  let letGo!: () => void;
  const left = new Promise<void>((resolve) => (letGo = resolve));
  await page.route(`${WEB}/bff/founding`, async (route) => {
    await left;
    await route.continue().catch(() => {});
  });
  await create(page).click();
  await page.evaluate(() => (window as unknown as { next: { router: { push: (path: string) => void } } }).next.router.push("/mes-entreprises"));
  await expect(title(page).filter({ visible: true })).toHaveText(NO_COMPANY);
  letGo();
  await page.waitForLoadState("networkidle");
  await expect(page).toHaveURL("/mes-entreprises");
  expect(await held(page)).toEqual([]);
});

test("the browser's own history restores a page that is already without the names", async ({ baseURL }) => {
  // As in tab-return.spec.ts: Playwright turns the back-forward cache off by a flag, here it is on; and Chromium does not
  // keep a `no-store` page of this kind, so this test alone takes that header off the document.
  const browser = await chromium.launch({ channel: "chromium", ignoreDefaultArgs: ["--disable-back-forward-cache"] });
  try {
    const context = await browser.newContext({ baseURL, viewport: DESKTOP, locale: "fr-FR", extraHTTPHeaders: fromEdge(test.info().testId) });
    const page = await context.newPage();
    await signIn(page);
    await context.route(`${WEB}${PATH}`, async (route) => {
      if (!route.request().isNavigationRequest()) return route.fallback();
      const response = await route.fetch({ maxRedirects: 0 });
      await route.fulfill({ response, headers: { ...response.headers(), "cache-control": "private, max-age=0" } });
    });
    await page.goto(PATH);
    await expect(companyField(page)).toBeEditable();
    await page.waitForLoadState("networkidle");
    await context.unrouteAll({ behavior: "ignoreErrors" });
    await typeBoth(page);
    await page.evaluate(
      ([find, names]) => {
        const holds = new Function(`return (${find})`)() as (names: string[]) => string[];
        const kept = window as unknown as { __restored?: { persisted: boolean; names: string[] } };
        window.addEventListener("pageshow", (event) => (kept.__restored = { persisted: event.persisted, names: holds(names as string[]) }), { capture: true });
      },
      [HELD, NAMES] as const,
    );
    await page.goto(`${STUB}/__stub/person-requests`);

    // Playwright loses hold of a page that the history restores: a session of the browser's own protocol reads it.
    const session = await context.newCDPSession(page);
    const ask = async <T>(expression: string) => (await session.send("Runtime.evaluate", { expression, returnByValue: true })).result.value as T;
    await ask("history.back()");
    await expect.poll(() => ask<string>("location.origin")).toBe(WEB);
    const why = await ask<string>('JSON.stringify(performance.getEntriesByType("navigation")[0].notRestoredReasons ?? null)');
    expect(await ask<object>("window.__restored"), `kept by the history: ${why}`).toEqual({ persisted: true, names: [] });
    await expect.poll(() => ask<string>('document.querySelector("main input")?.value ?? "no field"')).toBe("");
    expect(await ask<string[]>(`(${HELD})(${JSON.stringify(NAMES)})`)).toEqual([]);
  } finally {
    await browser.close();
  }
});

test("coming back to the tab keeps what was typed", async ({ page }) => {
  await openForm(page);
  await typeBoth(page);
  await leaveAndReturn(page);
  await page.waitForLoadState("networkidle");
  await expect(companyField(page)).toHaveValue(COMPANY);
  await expect(workspaceField(page)).toHaveValue(WORKSPACE);
  await expect(seenName(page)).toHaveText(COMPANY);
});

for (const { size, viewport } of VIEWPORTS) {
  test(`signing out from the page takes the names away, answered or not, ${size}`, async ({ page, context }) => {
    await page.setViewportSize(viewport);
    await openForm(page);

    // Without a connection nothing is sent: the person is still there, and so is what they typed.
    await typeBoth(page);
    await context.setOffline(true);
    await signOut(page).click();
    await expect(page.getByText("Vous êtes toujours connecté sur cet appareil.")).toBeVisible();
    await expect(companyField(page)).toHaveValue(COMPANY);
    await context.setOffline(false);

    // The answer is lost: the names are gone from the press on.
    let letGo!: () => void;
    const pressed = new Promise<void>((resolve) => (letGo = resolve));
    await page.route(`${WEB}/bff/sign-out`, async (route) => {
      await pressed;
      await route.abort("connectionreset");
    });
    await signOut(page).click();
    await expect(page.getByText("Déconnexion en cours")).toBeVisible();
    expect(await held(page)).toEqual([]);
    letGo();
    await expect(page.getByText("Vous êtes peut-être encore connecté sur cet appareil.")).toBeVisible();
    await expect(companyField(page)).toHaveValue("");
    expect(await held(page)).toEqual([]);
    await page.unrouteAll();

    await typeBoth(page);
    await signOut(page).click();
    await expect(state(page, "signed-out")).toBeVisible();
    expect(await held(page)).toEqual([]);
    await expect(page).toHaveURL(PATH);
    await expect(title(page)).toHaveText("Bienvenue");
    await expectNotKept(page);

    // The server signs the person out, and its answer is lost.
    await openForm(page);
    await typeBoth(page);
    let served = 0;
    await page.route(`${WEB}/bff/sign-out`, async (route) => {
      served = (await route.fetch()).status();
      await route.abort("connectionreset");
    });
    await signOut(page).click();
    await expect(page.getByText("Vous êtes peut-être encore connecté sur cet appareil.").or(page.locator("[data-session-ended]")).filter({ visible: true }).first()).toBeVisible();
    expect(served).toBe(200);
    expect(await held(page)).toEqual([]);
    await expect(page.locator("[data-session-ended]").filter({ visible: true })).toBeVisible();
    expect(await held(page)).toEqual([]);
    await expectNotKept(page);
  });
}

/**
 * The texts that the page cuts, the seen product shown. The design has that product run off the edge of the screen: what
 * is cut there is left out, but for the company's place, whose name and initials must be wholly in view.
 */
async function cutTexts(page: Page): Promise<string[]> {
  const allowed = await page.evaluate(() => {
    const product = document.querySelector("[data-seen-product]");
    const texts = (els: Iterable<Element>) => Array.from(els, (el) => el.textContent?.trim() ?? "");
    const all = Array.from(document.body.querySelectorAll("*")).filter((el) => Array.from(el.childNodes).some((node) => node.nodeType === Node.TEXT_NODE && node.textContent?.trim()));
    const elsewhere = new Set(texts(all.filter((el) => !product?.contains(el) || el.closest("[data-seen-company]"))));
    return texts(all.filter((el) => product?.contains(el))).filter((text) => !elsewhere.has(text));
  });
  const atTheEdge = new Set(allowed.flatMap((text) => [`text outside the viewport: ${text}`, `text cut off by an ancestor: ${text}`]));
  return (await clippedText(page)).filter((defect) => !atTheEdge.has(defect));
}

async function defects(page: Page): Promise<string[]> {
  if (!(await seen(page).isVisible())) return ruleDefects(page);
  const out = [
    ...(await horizontalOverflow(page)),
    ...(await cutTexts(page)),
    ...(await targetSizes(page)),
    ...(await textSizes(page)),
    ...(await lineLengths(page)),
  ];
  for (const { ratio, detail } of await statusIconRatios(page)) if (ratio < 3) out.push(`status icon below 3:1: ${ratio.toFixed(2)} (${detail})`);
  for (const field of await page.locator("main input:not([inert] *)").all()) {
    // The design's own colours: the `input` edge between the `card` of the field and the `muted` ground. After signing in
    // WCAG 2.2 AA stands for the rule on edges (ADR-ARCH-093): the edge tells the field from one of its two sides.
    const [edge, fill] = await field.evaluate((el) => [getComputedStyle(el).borderTopColor, getComputedStyle(el).backgroundColor]);
    const ratio = Math.max(contrast(compose(edge), compose(fill)), contrast(compose(edge), await surfaceBehind(field)));
    if (ratio < 3) out.push(`field's edge below 3:1: ${ratio.toFixed(2)}`);
  }
  // Wholly in the window, across, and in the frame that cuts the product.
  out.push(
    ...(await page.evaluate(() => {
      const frame = document.querySelector("[data-seen-product]")!.getBoundingClientRect();
      return Array.from(document.querySelectorAll("[data-seen-company], [data-seen-company] [data-menu-company], [data-seen-company] [data-company-initials]"))
        .filter((el) => {
          const box = el.getBoundingClientRect();
          return box.width === 0 || box.left < frame.left || box.top < frame.top || box.right > document.documentElement.clientWidth || box.bottom > frame.bottom;
        })
        .map((el) => `cut in the seen product: ${el.outerHTML.slice(0, 80)}`);
    })),
  );
  return out;
}

const refuseOpening = (page: Page) => page.route(`${WEB}/bff/founding/opening`, (route) => route.fulfill({ status: 503 }));

/** `held`: the page waits for an answer that does not come, so nothing else is waited for. */
type Screen = { name: string; open: (page: Page, context: BrowserContext) => Promise<void>; title?: string; held?: boolean };
const QUESTION = "Comment s'appelle votre entreprise ?";
const screens: Screen[] = [
  {
    name: "opening", held: true,
    open: async (page) => {
      await signIn(page);
      await page.route(`${WEB}/bff/founding/opening`, () => {});
      await page.goto(PATH);
      await expect(page.locator("[data-founding]").getByText("Lecture en cours")).toBeVisible();
    },
  },
  {
    name: "sending", title: QUESTION, held: true,
    open: async (page) => {
      await openForm(page);
      await typeBoth(page);
      await page.route(`${WEB}/bff/founding`, () => {});
      await create(page).click();
      await expect(create(page)).toHaveAttribute("aria-busy", "true");
    },
  },
  {
    name: "signing-out", held: true,
    open: async (page) => {
      await openForm(page);
      await page.route(`${WEB}/bff/sign-out`, () => {});
      await signOut(page).click();
      await expect(page.getByText("Déconnexion en cours")).toBeVisible();
    },
  },
  {
    name: "session-ended", title: "Connexion",
    open: async (page) => {
      await signIn(page);
      await page.route(`${WEB}/bff/founding/author`, (route) => route.fulfill({ status: 401 }));
      await page.goto(PATH);
    },
  },
  { name: "empty", title: QUESTION, open: openForm },
  {
    name: "typed", title: QUESTION,
    open: async (page) => {
      await openForm(page);
      await companyField(page).fill(COMPANY);
    },
  },
  {
    name: "workspace", title: QUESTION,
    open: async (page) => {
      await openForm(page);
      await typeBoth(page);
    },
  },
  {
    name: "missing", title: QUESTION,
    open: async (page) => {
      await openForm(page);
      await button(page, "Changer").click();
      await workspaceField(page).fill(" ");
      await create(page).click();
      await expect(page.getByText(MISSING)).toBeVisible();
      await expect(page.getByText(WORKSPACE_MISSING)).toBeVisible();
    },
  },
  {
    name: "too-long", title: QUESTION,
    open: async (page) => {
      await openForm(page);
      await companyField(page).fill("Constructions ".repeat(16).slice(0, 214));
      await create(page).click();
      await expect(page.getByText("Ce nom a 214 caractères. Le maximum est de 200.")).toBeVisible();
    },
  },
  {
    name: "long-word", title: QUESTION,
    open: async (page) => {
      await openForm(page);
      await companyField(page).fill("W".repeat(190));
      await expect(page.locator("[data-count]")).toHaveText("190 / 200");
    },
  },
  {
    name: "unconfirmed", title: QUESTION,
    open: async (page) => {
      await openForm(page);
      await typeBoth(page);
      await page.route(`${WEB}/bff/founding`, (route) => route.abort());
      await create(page).click();
      await expect(page.getByText(UNCONFIRMED)).toBeVisible();
    },
  },
  {
    name: "not-opened", title: NOT_OPENED,
    open: async (page) => {
      await signIn(page);
      await refuseOpening(page);
      await page.goto(PATH);
    },
  },
  {
    name: "companies", title: "Vous avez déjà des entreprises sur Rocelis.",
    open: async (page) => {
      await signIn(page);
      await foundByCall(page, COMPANY);
      await foundByCall(page, "Constructions".repeat(8));
      await page.goto(PATH);
    },
  },
  {
    name: "earlier", title: HAS_ONE,
    open: async (page, context) => {
      await openForm(page);
      await companyField(page).fill(COMPANY);
      await foundElsewhere(context, "Yao Bâtiment");
      await create(page).click();
    },
  },
  ...([["contact", 403, CONTACT], ["ended", 401, ENDED], ["defect", 400, DEFECT], ["interrupted", 409, INTERRUPTED]] as const).map(([name, status, told]) => ({
    name, title: QUESTION,
    open: async (page: Page) => {
      await openForm(page);
      await typeBoth(page);
      await page.route(`${WEB}/bff/founding`, (route) => route.fulfill({ status }));
      await create(page).click();
      await expect(page.getByText(told)).toBeVisible();
    },
  })),
  {
    name: "founded", title: "Vue d'ensemble",
    open: async (page) => {
      await openForm(page);
      await companyField(page).fill(COMPANY);
      await create(page).click();
      await expect(page.getByText(FOUNDED)).toBeVisible();
      await expect(noSite(page)).toBeVisible();
    },
  },
];
for (const { size, viewport } of VIEWPORTS) {
  for (const { name, open, title: heading, held: waits } of screens) {
    test(`the founding page meets the rules, ${name}, ${size}`, async ({ page, context }, testInfo) => {
      await page.setViewportSize(viewport);
      await open(page, context);
      if (heading) await expect(title(page)).toHaveText(heading);
      if (!waits) await page.waitForLoadState("networkidle");
      await settled(page);
      await page.screenshot({ path: `test-results/screens/${testInfo.project.name}-founding-${name}-${size}.png`, fullPage: true });
      expect(await defects(page)).toEqual([]);
      expect(await axeDefects(page)).toEqual({ violations: [], undecidedContrast: [] });
    });
  }

  test(`the design's words and values are on the page, ${size}`, async ({ page }) => {
    await page.setViewportSize(viewport);
    await openForm(page);
    const phone = size === "phone";
    const css = (target: ReturnType<typeof title>, ...names: string[]) =>
      target.evaluate((el, wanted) => {
        const s = getComputedStyle(el);
        return wanted.map((name) => s.getPropertyValue(name));
      }, names);
    const token = async (name: string) =>
      compose(await page.evaluate((variable) => {
        const probe = document.body.appendChild(document.createElement("div"));
        probe.style.backgroundColor = `var(${variable})`;
        const colour = getComputedStyle(probe).backgroundColor;
        probe.remove();
        return colour;
      }, name));
    const colour = async (target: ReturnType<typeof title>, name: string) => compose((await css(target, name))[0]);
    const box = async (target: ReturnType<typeof title>) => (await target.boundingBox())!;
    const [left, wide] = phone ? [16, 358] : [48, 460];

    const ground = page.locator("[data-founding]");
    expect(await colour(ground, "background-color")).toBe(await token("--muted"));
    expect((await box(ground)).height).toBeGreaterThanOrEqual(viewport.height);

    const welcome = page.getByText("Bienvenue", { exact: true });
    expect(await css(welcome, "font-size", "font-weight")).toEqual(["14px", "500"]);
    expect(await colour(welcome, "color")).toBe(await token("--muted-foreground"));

    const size1 = phone ? 28 : 34;
    const [fontSize, weight, lineHeight, spacing] = await css(title(page), "font-size", "font-weight", "line-height", "letter-spacing");
    expect([fontSize, weight]).toEqual([`${size1}px`, "600"]);
    expect(parseFloat(lineHeight)).toBeCloseTo(size1 * 1.12, 1);
    expect(parseFloat(spacing)).toBeCloseTo(size1 * -0.02, 1);
    expect(Math.round((await box(title(page))).height / parseFloat(lineHeight))).toBe(2);

    const label = page.getByText("Nom de l'entreprise", { exact: true }).and(page.locator("label"));
    await expect(label).toBeVisible();
    expect(await css(label, "font-size", "font-weight")).toEqual(["14px", "500"]);
    const field = companyField(page);
    await expect(field).toHaveAttribute("placeholder", "Yao Bâtiment");
    await expect(field).toHaveAttribute("autocomplete", "off");
    expect(await field.getAttribute("name")).toBeNull();
    expect(await box(field)).toMatchObject({ x: left, width: wide, height: phone ? 44 : 56 });
    expect(await css(field, "font-size", "font-weight", "border-top-width", "border-top-left-radius", "padding-left")).toEqual(["20px", "500", "1px", "10px", "16px"]);
    expect([await colour(field, "background-color"), await colour(field, "border-top-color")]).toEqual([await token("--card"), await token("--input")]);

    const submit = create(page);
    expect(await box(submit)).toMatchObject({ x: left, width: wide, height: phone ? 44 : 52 });
    expect(await css(submit, "font-size", "border-top-left-radius")).toEqual(["16px", "10px"]);
    expect(await colour(submit, "background-color")).toBe(await token("--primary"));
    await expect(submit.locator("svg.lucide-chevron-right")).toBeVisible();
    const note = page.getByText("Votre entreprise utilise déjà Rocelis ? Ne la créez pas une seconde fois : demandez une invitation à son responsable.");
    expect(await css(note, "font-size")).toEqual(["13px"]);
    expect(await css(button(page, "Changer"), "text-decoration-line")).toEqual(["underline"]);
    expect(await css(page.getByText("Vos chantiers seront rangés sous"), "font-size")).toEqual(["14px"]);
    await expect(page.locator("main:not([inert] *)")).not.toContainText(/espace/i);

    // The mark at the top; the sign-out beside it on a phone, at the bottom with the account on a computer.
    await expect(signOut(page)).toHaveCount(1);
    const [mark, out] = [await box(page.locator("[data-product]:not([inert] *)")), await box(signOut(page))];
    expect(mark.x).toBe(left);
    expect(mark.y).toBeLessThan(100);
    if (phone) expect(Math.abs(out.y + out.height / 2 - mark.y - mark.height / 2)).toBeLessThan(2);
    else {
      expect(out.y).toBeGreaterThan(viewport.height - 110);
      await expect(page.getByText("Votre compte", { exact: true }).and(page.locator(":not([inert] *)"))).toBeVisible();
    }

    // The error, in its colours, and the focus.
    await submit.click();
    await settled(page);
    const error = page.getByText(MISSING);
    expect(await colour(error, "color")).toBe(await token("--destructive"));
    expect(await colour(field, "border-top-color")).toBe(await token("--destructive"));
    expect((await box(error)).y).toBeGreaterThan((await box(field)).y);
    const ring = await focusIndicatorRatio(field);
    expect(ring.ratio, ring.detail).toBeGreaterThanOrEqual(3);

    // The product, seen: the real menu with the name as it is typed.
    await expect(seenName(page)).toHaveText("Votre entreprise");
    await expect(seenInitials(page)).toHaveCount(0);
    // An icon stands for the company until it has initials; the other one is the place's own.
    const icons = seen(page).locator("[data-seen-company] svg");
    await expect(icons).toHaveCount(2);
    await field.pressSequentially("Kouadio B");
    await expect(seenName(page)).toHaveText("Kouadio B");
    await expect(seenInitials(page)).toHaveText("KB");
    // A name of a usual length is drawn whole there, not shortened.
    await field.fill(COMPANY);
    expect(await seenName(page).locator("span").evaluate((el) => [el.textContent, el.scrollWidth <= el.clientWidth])).toEqual([COMPANY, true]);
    await expect(icons).toHaveCount(1);
    await expect(seen(page)).toContainText("Vue d'ensemble");
    await expect(seen(page)).toContainText("Aucun chantier pour le moment.");
    const product = await box(seen(page));
    expect(product.x + product.width).toBe(viewport.width);
    if (phone) expect(product.y).toBeGreaterThan((await box(note)).y + (await box(note)).height);
    else expect(product.x).toBeGreaterThan(left + wide);
    expect(await css(seen(page), "border-top-left-radius")).toEqual(["16px"]);
    expect((await css(seen(page), "box-shadow"))[0]).not.toBe("none");
    expect((await css(seen(page).locator("> div"), "scale"))[0]).toMatch(/^0\.86/);
    const outline = seen(page).locator("[data-seen-company]");
    expect(await colour(outline, "outline-color")).toBe(await token("--ring"));

    // It takes no focus, and is not read out.
    await expect(seen(page)).toHaveAttribute("inert", "");
    await expect(seen(page)).toHaveAttribute("aria-hidden", "true");
    expect(await page.locator("body").ariaSnapshot()).not.toContain("Boîte de réception");
    await page.evaluate(() => (document.activeElement as HTMLElement).blur());
    const controls = await interactive(page).and(page.locator(":not([inert] *)")).all();
    expect(controls.length).toBeGreaterThanOrEqual(4);
    for (let i = 0; i < controls.length + 3; i++) {
      await page.keyboard.press("Tab");
      expect(await page.evaluate(() => document.activeElement?.closest("[inert]") === null)).toBe(true);
      if (!(await page.evaluate(() => document.activeElement?.matches("[data-founding] *")))) continue;
      const { ratio, detail } = await focusIndicatorRatio(page.locator(":focus"));
      expect(ratio, detail).toBeGreaterThanOrEqual(3);
    }
    // The menu's shortcut would write the choice of the person's own menu.
    const before = await kept(page);
    await page.keyboard.press("Control+b");
    await expect(seen(page)).toContainText("Boîte de réception");
    expect(await kept(page)).toBe(before);
  });
}

test("nothing moves on the page for a person who asks for reduced motion", async ({ page }) => {
  await page.emulateMedia({ reducedMotion: "reduce" });
  await openForm(page);
  await companyField(page).fill(COMPANY);
  await page.route(`${WEB}/bff/founding`, () => {});
  await create(page).click();
  await expect(create(page)).toHaveAttribute("aria-busy", "true");
  expect(await page.evaluate(() => document.getAnimations().map((animation) => (animation.effect as KeyframeEffect).target?.outerHTML.slice(0, 100)))).toEqual([]);
});
