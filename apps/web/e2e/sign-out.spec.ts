import { type Browser, type BrowserContext, expect, type Page } from "@playwright/test";

import { accountButton, apiStatus, axeDefects, busyButton, choose, menuButton, ruleDefects, state } from "./checks";
import { focusIndicatorRatio, interactive } from "./rules";
import { test } from "./test";

// Signing out of the web application and ending every other session, in the built application (BP-002
// TSK-10, contract.md §3.2), with the stub as the identity host (playwright.config.ts).
const WEB = "http://127.0.0.1:3100";
const STUB = "http://127.0.0.1:4010";
const SESSION = "__Host-Http-session";
const NO_CONNECTION = "La connexion à votre compte demande du réseau. Réessayez une fois connecté.";
const UNCONFIRMED =
  "Vous êtes déconnecté sur cet appareil, mais le service n'a pas pu le confirmer. Pour plus de sûreté, reconnectez-vous plus tard et déconnectez vos autres appareils.";
const NOT_CLOSED =
  "Vous êtes déconnecté de ce navigateur, mais votre session n'a pas pu être fermée. Reconnectez-vous, puis déconnectez vos autres appareils.";
const OTHERS_NOT_ENDED = "Vos autres appareils n'ont pas pu être déconnectés. Reconnectez-vous, puis réessayez.";
const OTHERS_ENDED = "Vos autres appareils sont déconnectés.";

const signInButton = (page: Page) => page.getByRole("button", { name: "Se connecter" });
const signOut = (page: Page) => choose(page, "Se déconnecter");
const endOthers = (page: Page) => choose(page, "Déconnecter mes autres appareils");
/** The message shown: an element that announces one is there before it, empty. */
const status = (page: Page) => page.getByRole("status").filter({ hasText: /\S/ });

/** The person has a company: they act from the product's menu, on a phone unless a test says otherwise. */
async function setStub(data: { identityAvailable?: boolean }) {
  expect((await fetch(`${STUB}/__stub/state`, { method: "POST", body: JSON.stringify({ person: "one", ...data }) })).status).toBe(204);
}

test.beforeEach(() => setStub({}));
test.afterEach(() => setStub({}));

async function signIn(page: Page) {
  await page.goto("/");
  await signInButton(page).click();
  await expect(state(page, "signed-in")).toBeVisible();
  await page.waitForLoadState("networkidle");
}

const sessionCookie = async (context: BrowserContext) => (await context.cookies()).find((cookie) => cookie.name === SESSION);
const means = (page: Page) => page.evaluate(async () => (await fetch("/bff/identity/me/means")).status);

/** Another device of the same person: a browser of its own. */
async function otherDevice(browser: Browser) {
  const context = await browser.newContext({ baseURL: WEB });
  const page = await context.newPage();
  await signIn(page);
  return { context, page };
}

test("signing out shows the person signed out, and the former cookie reaches no session", { tag: "@dark" }, async ({ page, context, browser }) => {
  const other = await otherDevice(browser);
  await signIn(page);
  const former = (await sessionCookie(context))!;
  await signOut(page);

  await expect(state(page, "signed-out")).toBeVisible();
  await expect(signInButton(page)).toBeVisible();
  await expect(accountButton(page)).toHaveCount(0);
  await expect(menuButton(page)).toHaveCount(0);
  await expect(status(page)).toHaveCount(0);
  expect(await context.cookies()).toEqual([]);

  await context.addCookies([{ name: SESSION, value: former.value, url: "https://127.0.0.1/", secure: true, httpOnly: true, sameSite: "Strict" }]);
  expect(await means(page)).toBe(401);
  await page.reload();
  await expect(state(page, "ended")).toBeVisible();
  // This device only.
  expect(await means(other.page)).toBe(200);
  await other.context.close();
});

test("signing out while the identity host cannot be reached ends the session here, and says what is not confirmed", async ({ page, context }) => {
  await signIn(page);
  const former = (await sessionCookie(context))!;
  await setStub({ identityAvailable: false });
  await signOut(page);

  await expect(state(page, "signed-out")).toBeVisible();
  await expect(status(page)).toHaveText(UNCONFIRMED);
  expect(await context.cookies()).toEqual([]);

  await setStub({});
  await context.addCookies([{ name: SESSION, value: former.value, url: "https://127.0.0.1/", secure: true, httpOnly: true, sameSite: "Strict" }]);
  expect(await means(page)).toBe(401);
});

test("a session the server could not close is told as a failure", async ({ page, context }) => {
  await signIn(page);
  // The store cannot be made to fail from here: the answer is the one tests/server/sign-out.test.ts proves.
  await page.route("**/bff/sign-out", async (route) => {
    await context.clearCookies();
    await route.fulfill({ status: 503, json: { identityHost: "unconfirmed" } });
  });
  await signOut(page);
  await expect(state(page, "signed-out")).toBeVisible();
  await expect(status(page)).toHaveText(NOT_CLOSED);
});

test("a gateway's error is not a sign-out", async ({ page }) => {
  await signIn(page);
  await page.route("**/bff/sign-out", (route) => route.fulfill({ status: 503, body: "Service unavailable" }));
  await signOut(page);
  await expect(status(page)).toHaveText("La déconnexion n'a pas pu se faire. Vous êtes peut-être encore connecté. Réessayez dans un instant.");
  await expect(state(page, "signed-in")).toBeVisible();
  await expect(busyButton(page)).toHaveAttribute("aria-busy", "false");
});

for (const { name, act, still, maybe, path } of [
  {
    name: "signing out",
    act: signOut,
    still: "Vous êtes toujours connecté sur cet appareil.",
    maybe: "Vous êtes peut-être encore connecté sur cet appareil.",
    path: "**/bff/sign-out",
  },
  {
    name: "ending the other sessions",
    act: endOthers,
    still: "Vos autres appareils restent connectés.",
    maybe: "Vos autres appareils sont peut-être encore connectés.",
    path: "**/bff/identity/me/sessions/others",
  },
]) {
  test(`${name} without a connection says so, sends nothing and ends nothing`, async ({ page, context }) => {
    await signIn(page);
    const requests: string[] = [];
    context.on("request", (request) => requests.push(request.url()));
    await context.setOffline(true);
    await act(page);
    await expect(status(page)).toHaveText(`${NO_CONNECTION} ${still}`);
    await expect(busyButton(page)).toHaveAttribute("aria-busy", "false");
    expect(requests).toEqual([]);
    await context.setOffline(false);
    expect(await means(page)).toBe(200);
  });

  test(`${name} without an answer does not claim to know what has ended`, async ({ page }) => {
    await signIn(page);
    await page.route(path, (route) => route.abort("internetdisconnected"));
    await act(page);
    await expect(status(page)).toHaveText(`${NO_CONNECTION} ${maybe}`);
    await expect(state(page, "signed-in")).toBeVisible();
  });
}

test("BP002_AC_61_ending_every_other_session_asks_the_other_device_to_sign_in_again", async ({ page, browser }) => {
  const lost = await otherDevice(browser);
  expect(await means(lost.page)).toBe(200);
  await signIn(page);
  await endOthers(page);
  await expect(status(page)).toHaveText(OTHERS_ENDED);
  await expect(state(page, "signed-in")).toBeVisible();
  expect(await means(page)).toBe(200);

  expect(await means(lost.page)).toBe(401);
  await lost.context.close();
});

test("BP002_AC_61_a_device_whose_refresh_is_refused_is_asked_to_sign_in_again", async ({ page, browser }) => {
  const lost = await otherDevice(browser);
  await signIn(page);
  await endOthers(page);
  await expect(status(page)).toHaveText(OTHERS_ENDED);

  // It has no identity token yet, so its own request refreshes, and the refresh is refused.
  await endOthers(lost.page);
  await expect(state(lost.page, "ended")).toContainText("Votre session est terminée. Connectez-vous à nouveau.");
  await expect(signInButton(lost.page)).toBeVisible();
  await expect(accountButton(lost.page)).toHaveCount(0);
  await expect(status(lost.page)).toHaveText(OTHERS_NOT_ENDED);
  await lost.context.close();
});

test("a session ended elsewhere while its identity token still serves is told that the others were not ended", async ({ page }) => {
  await signIn(page);
  expect(await means(page)).toBe(200);
  await fetch(`${STUB}/__stub/end-sessions`, { method: "POST" });
  const answered = page.waitForResponse("**/bff/identity/me/sessions/others");
  await endOthers(page);
  expect((await answered).status()).toBe(401);
  await expect(status(page)).toHaveText(OTHERS_NOT_ENDED);
  await expect(state(page, "signed-in")).toBeVisible();
  // What it advises serves.
  await signOut(page);
  await expect(state(page, "signed-out")).toBeVisible();
});

test("ending the others from a tab left open after signing out in another says that nothing was ended", async ({ page, context }) => {
  await signIn(page);
  const tab = await context.newPage();
  await tab.goto("/");
  await expect(state(tab, "signed-in")).toBeVisible();
  await signOut(page);
  await expect(state(page, "signed-out")).toBeVisible();
  await endOthers(tab);
  await expect(state(tab, "signed-out")).toBeVisible();
  await expect(status(tab)).toHaveText(OTHERS_NOT_ENDED);
});

test("what a sign-out leaves unconfirmed is shown before the page is read again", async ({ page }) => {
  await signIn(page);
  await setStub({ identityAvailable: false });
  // The page read again never comes.
  let asked = false;
  const shown = new URL(page.url()).pathname;
  await page.route(
    (url) => url.pathname === shown,
    () => {
      asked = true;
    },
  );
  await signOut(page);
  await expect(status(page)).toHaveText(UNCONFIRMED);
  await expect.poll(() => asked).toBe(true);
  await expect(state(page, "signed-in")).toBeVisible();
});

test("the identity host in error on ending the others is told as a failure", async ({ page }) => {
  await signIn(page);
  await setStub({ identityAvailable: false });
  await endOthers(page);
  await expect(status(page)).toHaveText("Vos autres appareils n'ont pas pu être déconnectés. Réessayez dans un instant.");
  await expect(state(page, "signed-in")).toBeVisible();
});

test("a second press while one is pending sends nothing more", async ({ page }) => {
  await signIn(page);
  let sent = 0;
  let release!: () => void;
  const held = new Promise<void>((resolve) => (release = resolve));
  await page.route("**/bff/sign-out", async (route) => {
    sent += 1;
    await held;
    await route.continue();
  });
  await signOut(page);
  await expect(busyButton(page)).toHaveAttribute("aria-busy", "true");
  await signOut(page);
  await endOthers(page);
  release();
  await expect(state(page, "signed-out")).toBeVisible();
  expect(sent).toBe(1);
});

const screens: { name: string; open: (page: Page, context: BrowserContext) => Promise<void> }[] = [
  {
    name: "signed-out-unconfirmed",
    open: async (page) => {
      await setStub({ identityAvailable: false });
      await signOut(page);
      await expect(status(page)).toHaveText(UNCONFIRMED);
    },
  },
  {
    name: "others-ended",
    open: async (page) => {
      await endOthers(page);
      await expect(status(page)).toHaveText(OTHERS_ENDED);
    },
  },
  {
    name: "sign-out-no-connection",
    open: async (page, context) => {
      // A page that says what it waits for, which the overview of a person's only company has nothing to say of.
      await page.goto("/account/companies");
      await page.waitForLoadState("networkidle");
      await context.setOffline(true);
      await signOut(page);
      await expect(status(page)).toContainText(NO_CONNECTION);
      // The walk by the keyboard below leaves the page and comes back to it: from then on, until the connection is there, no
      // company is named, and no link leads to one. The screen is checked in that state from the start.
      await page.evaluate(() => void window.dispatchEvent(new Event("focus")));
      await expect(page.getByText("La connexion manque. Cette page sera relue dès son retour.")).toBeVisible({ timeout: 10_000 });
    },
  },
];

const sizes = [
  { size: "phone", suffix: "", viewport: { width: 390, height: 844 } },
  { size: "desktop", suffix: "-desktop", viewport: { width: 1280, height: 800 } },
];

for (const { name, open, size, suffix, viewport } of screens.flatMap((screen) => sizes.map((at) => ({ ...screen, ...at })))) {
  test(`the screen ${name} meets the rules, ${size}`, { tag: "@dark" }, async ({ page, context }, testInfo) => {
    await page.setViewportSize(viewport);
    await signIn(page);
    await expect(apiStatus(page, "available")).toBeAttached();
    await open(page, context);
    await page.waitForLoadState("networkidle");
    await page.screenshot({ path: `test-results/screens/${testInfo.project.name}-${name}${suffix}.png`, fullPage: true });
    await expect(page.locator("html")).toHaveAttribute("lang", "fr");
    // Signing in is the primary action of a person signed out; a person signed in has the overview's own, in the site header.
    await expect(page.locator('[data-slot="button"].bg-primary')).toHaveText({ "signed-out-unconfirmed": ["Se connecter"], "sign-out-no-connection": [] }[name] ?? ["Nouveau chantier"]);
    await expect(page.locator("[data-status-message]").filter({ visible: true }).locator("[data-status-icon]")).toHaveCount(1);
    if (size === "desktop") {
      const message = (await page.locator("[data-status-message]").filter({ visible: true }).boundingBox())!;
      if (name === "signed-out-unconfirmed") {
        // Under the header's line, on the margin of the product's name.
        const product = (await page.getByRole("banner").getByText("Rocelis").boundingBox())!;
        expect(message.y).toBeGreaterThan(product.y + product.height);
        expect(message.x).toBe(product.x);
      } else {
        // At the top of the content, under the site header, which has the title, and on the content's margin.
        const title = (await page.getByRole("heading", { level: 1 }).boundingBox())!;
        const trigger = (await menuButton(page).boundingBox())!;
        expect(message.y).toBeGreaterThan(title.y + title.height);
        expect(message.x).toBe(trigger.x + 4);
      }
    }
    expect(await ruleDefects(page)).toEqual([]);
    for (const control of await interactive(page).all()) {
      await control.focus();
      await page.keyboard.press("Shift+Tab");
      await page.keyboard.press("Tab");
      const { ratio, detail } = await focusIndicatorRatio(control);
      expect(ratio, detail).toBeGreaterThanOrEqual(3);
    }
    expect(await axeDefects(page)).toEqual({ violations: [], undecidedContrast: [] });
  });
}
