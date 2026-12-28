import { DatabaseSync } from "node:sqlite";

import { type BrowserContext, expect, type Page, test } from "@playwright/test";

import { accountButton, axeDefects, choose, openAccount, ruleDefects } from "./checks";
import { focusIndicatorRatio, interactive } from "./rules";

// What a person finds on the first page, in the built application (issue #558, BP-001 TSK-2, BP001-AC-26):
// their company, read by the web application's server with their own session. The stub's PEOPLE
// (stub-api.mjs) are who signs in.
const WEB = "http://127.0.0.1:3100";
const STUB = "http://127.0.0.1:4010";
const IDENTITY = "http://localhost:4010";
const SESSION = "__Host-Http-session";

const COMPANY = "Entreprise de test";
const NONE = "Vous n'avez pas encore d'entreprise sur Rocelis.";
const NOT_READ = "Vos informations n'ont pas pu être lues";
const ENDED = "Votre session est terminée. Connectez-vous à nouveau.";
const NEXT = "Vos chantiers et vos contrôles sécurité s'afficheront ici. Vous n'avez rien à faire pour le moment.";
const INVITATION = "Créez votre entreprise pour centraliser les contrôles, les non-conformités et les actions à mener, chantier par chantier.";
const OWN = "Vos contrôles, vos non-conformités et vos actions à mener, chantier par chantier.";

const VIEWPORTS = [
  { name: "phone", viewport: { width: 390, height: 844 } },
  { name: "desktop", viewport: { width: 1280, height: 800 } },
];

const title = (page: Page) => page.getByRole("heading", { level: 1 });
const button = (page: Page, name: string) => page.getByRole("button", { name, exact: true });
const state = (page: Page, value: string) => page.locator(`[data-sign-in-state="${value}"]`);

type Stub = { available?: boolean; delayMs?: number; person?: string; tokenSeconds?: number };
async function setStub(data: Stub) {
  expect((await fetch(`${STUB}/__stub/state`, { method: "POST", body: JSON.stringify(data) })).status).toBe(204);
}

/** Signs in as one of the stub's people, whom the session keeps whatever the stub is told later. */
async function signInAs(page: Page, person: string, more: Stub = {}) {
  await setStub({ person, ...more });
  await page.goto("/");
  await button(page, "Se connecter").click();
  await expect(state(page, "signed-in")).toBeVisible();
  await expect(title(page)).toBeVisible();
}

/** Makes the server's session store fail while `run` runs: its table is away. */
async function withoutSessions(run: () => Promise<void>) {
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

async function withEndedSession(context: BrowserContext) {
  await context.addCookies([{ name: SESSION, value: "A".repeat(43), url: "https://127.0.0.1/", secure: true, httpOnly: true, sameSite: "Strict" }]);
}

test.beforeEach(() => setStub({}));
test.afterEach(() => setStub({}));

type Screen = {
  name: string;
  open: (page: Page, context: BrowserContext) => Promise<void>;
  title: string;
  texts?: string[];
  primary: string[];
  /** The other buttons. */
  others: string[];
  message?: string;
  /** The statement's sentence, on a computer: never an invitation for whoever may have a company (BP001-AC-26). */
  sentence: string;
  /** What the account's menu holds; without it, the header holds the product alone. */
  menu?: { connected: boolean; items: string[] };
  sessionsAway?: boolean;
};
const ACCOUNT = ["Votre compte"];
const ACTIONS = ["Se déconnecter", "Déconnecter mes autres appareils"];
const CONNECTED = { connected: true, items: ACTIONS };

const screens: Screen[] = [
  { name: "signed-out", sentence: INVITATION, open: async (page) => void (await page.goto("/")), title: "Bienvenue", primary: ["Se connecter"], others: [] },
  {
    name: "signed-out-service-unavailable", sentence: INVITATION,
    open: async (page) => {
      await setStub({ available: false });
      await page.goto("/");
    },
    title: "Bienvenue",
    message: "Le service ne répond pas. Vérifiez votre connexion, puis vérifiez à nouveau.",
    primary: ["Se connecter"],
    others: ["Vérifier à nouveau"],
  },
  {
    name: "session-ended", sentence: INVITATION,
    open: async (page, context) => {
      await withEndedSession(context);
      await page.goto("/");
    },
    title: "Connexion",
    message: ENDED,
    primary: ["Se connecter"],
    others: [],
  },
  { name: "session-ended-at-the-service", sentence: INVITATION, menu: { connected: false, items: ACTIONS }, open: (page) => signInAs(page, "ended-meanwhile"), title: "Connexion", message: ENDED, primary: ["Se connecter"], others: ACCOUNT },
  {
    name: "account-unavailable", sentence: OWN, menu: { connected: false, items: ["Se déconnecter"] },
    open: async (page) => {
      await signInAs(page, "one");
    },
    sessionsAway: true,
    title: "Votre compte",
    message: "Votre compte ne peut pas être lu. Réessayez dans un instant.",
    primary: ["Réessayer"],
    others: ACCOUNT,
  },
  { name: "company", sentence: OWN, menu: CONNECTED, open: (page) => signInAs(page, "one"), title: COMPANY, texts: ["Chantier Nord", NEXT], primary: [], others: ACCOUNT },
  { name: "company-same-name", sentence: OWN, menu: CONNECTED, open: (page) => signInAs(page, "same-name"), title: "Kouassi BTP", texts: [NEXT], primary: [], others: ACCOUNT },
  { name: "company-not-read", sentence: OWN, menu: CONNECTED, open: (page) => signInAs(page, "company-hidden"), title: "Chantier Nord", texts: [NEXT], primary: [], others: ACCOUNT },
  {
    name: "several", sentence: OWN, menu: CONNECTED,
    open: (page) => signInAs(page, "several"),
    title: "Vos espaces de travail",
    texts: [COMPANY, "Espace de travail : Chantier Nord", "Espace de travail : Kouassi BTP", "Travaux de la rive sud", NEXT],
    primary: [],
    others: ACCOUNT,
  },
  {
    name: "no-company", sentence: INVITATION, menu: CONNECTED,
    open: (page) => signInAs(page, "none"),
    title: NONE,
    texts: ["Si votre entreprise utilise déjà Rocelis, adressez-vous à la personne qui en est responsable."],
    primary: [],
    others: ACCOUNT,
  },
  {
    name: "workspaces-not-read", sentence: OWN, menu: CONNECTED,
    open: async (page) => {
      await signInAs(page, "one");
      await setStub({ available: false });
      await page.reload();
    },
    title: NOT_READ,
    message: "Nous ne pouvons pas dire pour l'instant si vous avez une entreprise sur Rocelis. Réessayez dans un instant.",
    primary: ["Réessayer"],
    others: [...ACCOUNT, "Vérifier à nouveau"],
  },
];

for (const { name: size, viewport } of VIEWPORTS) {
  test.describe(size, () => {
    test.use({ viewport });

    for (const screen of screens) {
      test(`the first page, ${screen.name}, meets the rules`, async ({ page, context }, testInfo) => {
        await screen.open(page, context);
        const check = async () => {
          await expect(title(page)).toHaveText(screen.title);
          await expect(page.locator("[data-api-status]:not([data-api-status=pending])")).toBeAttached();
          await page.waitForLoadState("networkidle");
          await page.screenshot({ path: `test-results/screens/${testInfo.project.name}-${size}-first-page-${screen.name}.png`, fullPage: true });

          await expect(page.getByRole("banner")).toContainText("Rocelis");
          for (const text of screen.texts ?? []) await expect(page.getByText(text, { exact: true }).first()).toBeVisible();
          // A workspace named as its company is said once.
          if (screen.name === "company-same-name") await expect(page.getByRole("main").getByText(screen.title)).toHaveCount(1);
          const primary = page.locator('[data-slot="button"].bg-primary');
          await expect(primary).toHaveText(screen.primary);
          await expect(page.locator('[data-slot="button"]:not(.bg-primary), [data-slot="dropdown-menu-trigger"]')).toHaveText(screen.others);
          await expect(page.getByRole("button")).toHaveCount(screen.primary.length + screen.others.length);
          await expect(page.getByRole("link")).toHaveCount(0);
          // A message by its colour, its icon and its word.
          const message = page.locator("[data-status-message]", { hasText: screen.message }).filter({ visible: true });
          if (screen.message) {
            await expect(message.first()).toContainText(/Attention|Indisponible/);
            await expect(message.first().locator("[data-status-icon]")).toHaveCount(1);
            await expect(message.first().locator("p").first()).toHaveCSS("font-weight", "600");
          } else await expect(message).toHaveCount(0);

          const text = await page.locator("body").innerText();
          expect(text).not.toMatch(/déclarée|declared/i);
          if (screen.name !== "several") expect(text).not.toMatch(/espace/i);
          if (screen.title !== NONE) expect(text).not.toContain(NONE);
          if (screen.message) expect(text).not.toContain(COMPANY);

          // The statement is for a computer only, in the words that fit what is known of the person.
          const shown = [INVITATION, OWN].map((sentence) => page.getByRole("complementary").getByText(sentence, { exact: true }));
          const wanted = size === "desktop" ? screen.sentence : undefined;
          await expect(shown[0]).toBeVisible({ visible: wanted === INVITATION });
          await expect(shown[1]).toBeVisible({ visible: wanted === OWN });

          expect(await ruleDefects(page)).toEqual([]);
          for (const control of await interactive(page).all()) {
            await control.focus();
            await page.keyboard.press("Shift+Tab");
            await page.keyboard.press("Tab");
            const { ratio, detail } = await focusIndicatorRatio(control);
            expect(ratio, detail).toBeGreaterThanOrEqual(3);
          }
          expect(await axeDefects(page)).toEqual({ violations: [], undecidedContrast: [] });

          // Nothing outside the menu says that the person is signed in (« Votre session est terminée »).
          await expect(page.getByText("Connecté", { exact: true })).toHaveCount(0);
          if (!screen.menu) return expect(page.getByRole("banner").getByRole("button")).toHaveCount(0);
          const menu = await openAccount(page);
          await page.screenshot({ path: `test-results/screens/${testInfo.project.name}-${size}-first-page-${screen.name}-menu.png` });
          await expect(menu.getByText("Connecté", { exact: true })).toHaveCount(screen.menu.connected ? 1 : 0);
          await expect(menu.getByRole("menuitem")).toHaveText(screen.menu.items);
          expect(await ruleDefects(page)).toEqual([]);
          // The page behind was checked without it.
          expect(await axeDefects(page, '[role="menu"]')).toEqual({ violations: [], undecidedContrast: [] });
          for (const item of screen.menu.items) {
            await page.keyboard.press("ArrowDown");
            const control = menu.getByRole("menuitem", { name: item, exact: true });
            await expect(control).toBeFocused();
            const { ratio, detail } = await focusIndicatorRatio(control);
            expect(ratio, detail).toBeGreaterThanOrEqual(3);
          }
          await page.keyboard.press("Escape");
          await expect(menu).toHaveCount(0);
          await expect(accountButton(page)).toBeFocused();
        };
        if (!screen.sessionsAway) return check();
        await withoutSessions(async () => {
          await page.reload();
          await check();
        });
        // Trying again serves once the sessions can be read.
        await button(page, "Réessayer").click();
        await expect(title(page)).toHaveText(COMPANY);
      });
    }
  });
}

test("trying again shows the company once the service answers", async ({ page }) => {
  await signInAs(page, "one");
  await setStub({ available: false });
  await page.reload();
  await expect(title(page)).toHaveText(NOT_READ);
  await setStub({});
  await button(page, "Réessayer").click();
  await expect(title(page)).toHaveText(COMPANY);
  await expect(button(page, "Réessayer")).toHaveCount(0);
});

test("trying again by the keyboard leads to what it brought", async ({ page }) => {
  await signInAs(page, "one");
  await setStub({ available: false });
  await page.reload();
  await expect(title(page)).toHaveText(NOT_READ);
  await setStub({});
  await button(page, "Réessayer").press("Enter");
  await expect(title(page)).toHaveText(COMPANY);
  await expect(title(page)).toBeFocused();

  await setStub({ available: false });
  await page.reload();
  const service = page.getByRole("region", { name: "État du service" });
  await setStub({});
  await button(page, "Vérifier à nouveau").press("Enter");
  await expect(service).toContainText("Le service répond.");
  await expect(service).toBeFocused();
});

test("two persons in two browsers each see their own company", async ({ page, browser }) => {
  await signInAs(page, "one");
  const context = await browser.newContext({ baseURL: WEB });
  const other = await context.newPage();
  await signInAs(other, "same-name");
  for (let round = 0; round < 2; round++) {
    await Promise.all([page.reload(), other.reload()]);
    await expect(title(page)).toHaveText(COMPANY);
    await expect(title(other)).toHaveText("Kouassi BTP");
    expect(await page.content()).not.toContain("Kouassi BTP");
    expect(await other.content()).not.toContain(COMPANY);
  }
  await context.close();
});

type Answer = { path: string; type: string; cache: string; body: string | undefined };

/** The answers of the web application to the browser, each read as it comes: the browser forgets it with its page. */
function answers(page: Page): () => Promise<Answer[]> {
  const seen: Promise<Answer>[] = [];
  page.on("response", (response) => {
    if (!response.url().startsWith(WEB) || response.status() !== 200) return;
    const { "content-type": type = "", "cache-control": cache = "" } = response.headers();
    const path = new URL(response.url()).pathname;
    seen.push(response.text().then((body) => ({ path, type: type.split(";")[0], cache, body }), () => ({ path, type, cache, body: undefined })));
  });
  return async () => {
    const all = await Promise.all(seen);
    // Nothing the first page received is left unread.
    expect(all.filter(({ path, body }) => path === "/" && body === undefined)).toEqual([]);
    return all;
  };
}

test("the page of a person is stored by no cache, and leaves with them", async ({ page }) => {
  await signInAs(page, "one");
  const seen = answers(page);
  // The document, then the React Server Component answer of a page read again.
  await page.reload();
  await expect(title(page)).toHaveText(COMPANY);
  await page.waitForLoadState("networkidle");
  await setStub({ available: false });
  await page.reload();
  await expect(title(page)).toHaveText(NOT_READ);
  await page.waitForLoadState("networkidle");
  await setStub({});
  await button(page, "Réessayer").click();
  await expect(title(page)).toHaveText(COMPANY);
  await page.waitForLoadState("networkidle");
  const holding = (await seen()).filter(({ body }) => body?.includes(COMPANY));
  for (const { path, cache } of holding) expect(cache, path).toContain("no-store");
  expect(new Set(holding.map(({ type }) => type))).toEqual(new Set(["text/html", "text/x-component"]));

  await choose(page, "Se déconnecter");
  await expect(state(page, "signed-out")).toBeVisible();
  expect(await page.content()).not.toContain(COMPANY);
  expect(await (await page.request.get("/")).text()).not.toContain(COMPANY);
  await page.reload();
  await expect(title(page)).toHaveText("Bienvenue");

  // Another person, in the same browser.
  await signInAs(page, "same-name");
  await expect(title(page)).toHaveText("Kouassi BTP");
  await page.goto("/sign-in");
  await page.goBack();
  await expect(title(page)).toHaveText("Kouassi BTP");
  // As far back as the browser goes in this application, then forward again.
  for (const go of ["goBack", "goBack", "goBack", "goForward", "goForward", "goForward"] as const) {
    await page[go]().catch(() => null);
    if (!page.url().startsWith(WEB)) continue;
    await page.waitForLoadState("networkidle");
    expect(await page.content(), page.url()).not.toContain(COMPANY);
  }
  await page.goto("/");
  await expect(title(page)).toHaveText("Kouassi BTP");
});

test("no token reaches the browser, even in a name, and the browser calls the web application only", async ({ page }) => {
  // The tokens the stub gives all start so (tests/support/fake-identity-host.mjs).
  const token = /(access-(api|identity)|refresh)-[A-Za-z0-9_-]{20}/;
  const seen = answers(page);
  const elsewhere: string[] = [];
  page.on("request", (request) => {
    if (!request.url().startsWith(WEB) && !(request.isNavigationRequest() && request.url().startsWith(`${IDENTITY}/connect/authorize`))) elsewhere.push(request.url());
  });
  for (const [person, shown] of [
    ["one", COMPANY],
    ["token-in-workspace", NOT_READ],
    ["token-in-company", "Chantier Nord"],
  ]) {
    await signInAs(page, person);
    await expect(title(page)).toHaveText(shown);
    await page.waitForLoadState("networkidle");
    // The page read again by the browser's own request too.
    await setStub({ available: false });
    await page.reload();
    await expect(title(page)).toHaveText(NOT_READ);
    await page.waitForLoadState("networkidle");
    await setStub({});
    await button(page, "Réessayer").click();
    await expect(page.locator("[data-api-status=available]")).toBeAttached();
    await expect(title(page)).toHaveText(shown);
    await page.waitForLoadState("networkidle");
    await choose(page, "Se déconnecter");
    await expect(state(page, "signed-out")).toBeVisible();
  }
  const bodies = (await seen()).map(({ body }) => body ?? "");
  expect(bodies.some((body) => body.includes(COMPANY))).toBe(true);
  expect(bodies.filter((body) => token.test(body))).toEqual([]);
  expect(elsewhere).toEqual([]);
});

test("a session whose refresh is refused ends, and the whole page says so", async ({ page }) => {
  // Tokens refreshed before each use.
  await signInAs(page, "one", { tokenSeconds: 20 });
  await expect(title(page)).toHaveText(COMPANY);
  await fetch(`${STUB}/__stub/end-sessions`, { method: "POST" });
  await page.reload();
  await expect(state(page, "ended")).toContainText(ENDED);
  await expect(button(page, "Se connecter")).toHaveCount(1);
  await expect(accountButton(page)).toHaveCount(0);
});

test("a session the API refuses is told over, and the page is read again once", async ({ page }) => {
  await signInAs(page, "one");
  await fetch(`${STUB}/__stub/end-sessions`, { method: "POST" });
  const again: string[] = [];
  page.on("request", (request) => {
    if (new URL(request.url()).pathname === "/" && !request.isNavigationRequest()) again.push(request.url());
  });
  await page.reload();
  await expect(page.getByText(ENDED)).toBeVisible();
  await expect(button(page, "Se connecter")).toBeVisible();
  // The web application still holds the session: it can be closed here.
  const menu = await openAccount(page);
  await expect(menu.getByRole("menuitem", { name: "Se déconnecter" })).toBeVisible();
  await expect(page.getByText("Connecté", { exact: true })).toHaveCount(0);
  await page.keyboard.press("Escape");
  await page.waitForLoadState("networkidle");
  await page.waitForTimeout(1500);
  expect(again).toHaveLength(1);
  await setStub({ person: "one" });
  await button(page, "Se connecter").click();
  await expect(title(page)).toHaveText(COMPANY);
});

test("a session that ends between the workspaces and the company is told over", async ({ page }) => {
  await signInAs(page, "ended-meanwhile");
  await expect(page.getByText(ENDED)).toBeVisible();
  await expect(button(page, "Se connecter")).toBeVisible();
  await expect(page.getByText("Chantier Nord")).toHaveCount(0);
});

test("what a screen reader announces is there before the message", async ({ page }) => {
  await signInAs(page, "one");
  const announced = page.getByRole("banner").getByRole("status");
  await expect(announced).toHaveCount(1);
  await expect(announced).toHaveText("");
  await announced.evaluate((element) => element.setAttribute("data-same", ""));
  await choose(page, "Déconnecter mes autres appareils");
  await expect(announced).not.toHaveText("");
  await expect(announced).toHaveAttribute("data-same", "");
});

test("a session the API refuses can still be signed out of", async ({ page }) => {
  await signInAs(page, "ended-meanwhile");
  await expect(page.getByText(ENDED)).toBeVisible();
  await choose(page, "Se déconnecter");
  await expect(state(page, "signed-out")).toBeVisible();
});

test("signing out without a connection, once the API refused the session, never says that the person is connected", async ({ page, context }) => {
  await signInAs(page, "ended-meanwhile");
  await expect(page.getByText(ENDED)).toBeVisible();
  await page.waitForLoadState("networkidle");
  const requests: string[] = [];
  context.on("request", (request) => requests.push(request.url()));
  await context.setOffline(true);
  await choose(page, "Se déconnecter");
  const announced = page.getByRole("banner").getByRole("status");
  await expect(announced).toHaveText("La connexion à votre compte demande du réseau. Réessayez une fois connecté.", { useInnerText: true });
  expect(await page.locator("body").innerText()).not.toMatch(/(toujours|encore) connecté|^Connecté$/m);
  await expect(page.getByText(ENDED)).toBeVisible();
  expect(requests).toEqual([]);
});

test("a menu opened before the page learns that the session is over stops saying « Connecté »", async ({ page }) => {
  await signInAs(page, "ended-meanwhile");
  await setStub({ person: "ended-meanwhile", delayMs: 1800 });
  await page.goto("/", { waitUntil: "commit" });
  const menu = await openAccount(page);
  const connected = menu.getByText("Connecté", { exact: true });
  await expect(connected).toBeVisible();
  await expect(page.locator("[data-session-ended]")).toBeAttached();
  await expect(connected).toBeHidden();
  await expect(menu.getByRole("menuitem")).toHaveText(ACTIONS);
});

test("the statement says nothing of a company while the companies are read", async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await signInAs(page, "one");
  await setStub({ delayMs: 1800 });
  await page.goto("/", { waitUntil: "commit" });
  await expect(state(page, "signed-in")).toContainText("Lecture en cours");
  for (const sentence of [INVITATION, OWN]) await expect(page.getByText(sentence)).toHaveCount(0);
  await expect(page.getByText(OWN)).toBeVisible();
});

test("the answer of an action stays, in the place that was there before, once the person is signed out", async ({ page }) => {
  await signInAs(page, "one");
  const announced = page.getByRole("banner").getByRole("status");
  await announced.evaluate((element) => element.setAttribute("data-same", ""));
  await fetch(`${STUB}/__stub/state`, { method: "POST", body: JSON.stringify({ identityAvailable: false }) });
  await choose(page, "Se déconnecter");
  await expect(state(page, "signed-out")).toBeVisible();
  await expect(page.getByRole("menu")).toHaveCount(0);
  await expect(announced).toContainText("Vous êtes déconnecté sur cet appareil");
  await expect(announced).toHaveAttribute("data-same", "");
  // The account's button is gone: the focus is on the title of what took its place.
  await expect(title(page)).toBeFocused();
});

test("a slow service holds back neither the header nor signing out", async ({ page }) => {
  await signInAs(page, "one");
  await setStub({ delayMs: 2500 });
  await page.goto("/", { waitUntil: "commit" });
  await expect(state(page, "signed-in")).toContainText("Lecture en cours");
  await expect(title(page)).toHaveCount(0);
  await choose(page, "Se déconnecter");
  await expect(state(page, "signed-out")).toBeVisible();
  await expect(title(page)).toHaveText("Bienvenue");
});

test("nothing moves for a person who asked for reduced motion", async ({ page }) => {
  await page.emulateMedia({ reducedMotion: "reduce" });
  await signInAs(page, "one");
  await setStub({ available: false, delayMs: 2500 });
  const running = () => page.evaluate(() => document.getAnimations().filter((animation) => animation.playState === "running").length);
  await page.goto("/", { waitUntil: "commit" });
  await expect(state(page, "signed-in")).toContainText("Lecture en cours");
  expect(await running()).toBe(0);
  await expect(title(page)).toHaveText(NOT_READ);
  await button(page, "Réessayer").click();
  await expect(button(page, "Réessayer")).toHaveAttribute("aria-busy", "true");
  expect(await running()).toBe(0);
});
