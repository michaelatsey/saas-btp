import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

import { type BrowserContext, expect, type Page, test } from "@playwright/test";

import { axeDefects, ruleDefects } from "./checks";
import { focusIndicatorRatio, interactive } from "./rules";

// The web sign-in in the built application (BP-002 TSK-1, TSK-2, ADR-ARCH-059 decision 6), with the
// stub as the identity host, on another site than the application's (playwright.config.ts).
const WEB = "http://127.0.0.1:3100";
const IDENTITY = "http://localhost:4010";
const STUB = "http://127.0.0.1:4010";
/** The message shown: an element that announces one is there before it, empty. */
const status = (page: Page) => page.getByRole("status").filter({ hasText: /\S/ });
const NO_CONNECTION = "La connexion à votre compte demande du réseau. Réessayez une fois connecté.";
const LOGIN = "__Host-Http-login";
const SESSION = "__Host-Http-session";

const signInButton = (page: Page) => page.getByRole("button", { name: "Se connecter" });
const state = (page: Page, value: string) => page.locator(`[data-sign-in-state="${value}"]`);

/** A session that is over: the browser still names it. */
async function withEndedSession(context: BrowserContext) {
  // The browser takes a `__Host-` cookie from the tooling for an https URL only; cookies ignore the port.
  await context.addCookies([{ name: SESSION, value: "A".repeat(43), url: "https://127.0.0.1/", secure: true, httpOnly: true, sameSite: "Strict" }]);
}

async function cookie(context: BrowserContext, name: string) {
  return (await context.cookies()).find((found) => found.name === name);
}

const entries: { name: string; path: string; ended?: boolean }[] = [
  { name: "the_first_page", path: "/" },
  { name: "the_first_page_after_a_session_ended", path: "/", ended: true },
  { name: "the_sign_in_page", path: "/sign-in" },
];

for (const { name, path, ended } of entries) {
  test(`BP002_AC_07_signing_in_without_a_connection_says_so_and_sends_nothing_from_${name}`, async ({ page, context }) => {
    if (ended) await withEndedSession(context);
    await page.goto(path);
    await page.waitForLoadState("networkidle");
    if (ended) await expect(state(page, "ended")).toContainText("Votre session est terminée. Connectez-vous à nouveau.");

    const requests: string[] = [];
    const opened: Page[] = [];
    context.on("request", (request) => requests.push(request.url()));
    context.on("page", (other) => opened.push(other));
    await context.setOffline(true);
    // Every way to sign in that the page offers.
    await expect(signInButton(page)).toHaveCount(1);
    await expect(page.locator('a[href*="sign-in"]')).toHaveCount(0);
    await signInButton(page).click();

    await expect(status(page)).toHaveText(NO_CONNECTION);
    await expect(signInButton(page)).toHaveAttribute("aria-busy", "false");
    expect(requests).toEqual([]);
    expect(opened).toEqual([]);
    expect(page.url()).toBe(`${WEB}${path}`);
    expect(await cookie(context, LOGIN)).toBeUndefined();
  });
}

test("BP002_AC_07_a_browser_that_says_online_but_reaches_nothing_gets_the_same_text", async ({ page }) => {
  await page.goto("/sign-in");
  await page.route("**/bff/sign-in", (route) => route.abort("internetdisconnected"));
  await signInButton(page).click();
  await expect(status(page)).toHaveText(NO_CONNECTION);
  expect(page.url()).toBe(`${WEB}/sign-in`);
});

test("BP002_AC_07_an_answer_past_the_limit_opens_no_page", async ({ page }) => {
  await page.clock.install();
  await page.goto("/sign-in");
  let answer!: () => void;
  const late = new Promise<void>((resolve) => (answer = resolve));
  let asked!: () => void;
  const received = new Promise<void>((resolve) => (asked = resolve));
  await page.route("**/bff/sign-in", async (route) => {
    asked();
    await late;
    await route.fulfill({ json: { authorizationUrl: `${IDENTITY}/late` } }).catch(() => {});
  });
  await signInButton(page).click();
  await received;
  await page.clock.fastForward(10_001);
  await expect(status(page)).toHaveText(NO_CONNECTION);
  answer();
  await page.clock.fastForward(5000);
  await expect(status(page)).toHaveText(NO_CONNECTION);
  expect(page.url()).toBe(`${WEB}/sign-in`);
});

test("a server that cannot start the sign-in is told apart from no connection", async ({ page }) => {
  await page.goto("/sign-in");
  await page.route("**/bff/sign-in", (route) => route.fulfill({ status: 500 }));
  await signInButton(page).click();
  await expect(status(page)).toHaveText("La connexion n'a pas pu commencer. Réessayez dans un instant.");
});

test("a sign-in round trip ends signed in, in the same tab, the cookies as ADR-ARCH-059 decides", async ({ page, context }) => {
  const navigations: string[] = [];
  const loginCookies: Awaited<ReturnType<typeof cookie>>[] = [];
  page.on("request", (request) => request.isNavigationRequest() && navigations.push(request.url().split("?")[0]));
  await page.goto("/");
  await expect(state(page, "signed-out")).toBeVisible();
  // Seen on its way to the identity host, while the transaction is open.
  await context.route(`${IDENTITY}/connect/authorize*`, async (route) => {
    loginCookies.push(await cookie(context, LOGIN));
    await route.continue();
  });
  await signInButton(page).click();

  await expect(state(page, "signed-in")).toBeVisible();
  await expect(signInButton(page)).toHaveCount(0);
  expect(page.url()).toBe(`${WEB}/`);
  expect(navigations).toEqual([
    `${WEB}/`,
    `${IDENTITY}/connect/authorize`,
    `${WEB}/bff/sign-in/callback`,
    `${WEB}/sign-in/complete`,
    `${WEB}/bff/sign-in/complete`,
    `${WEB}/`,
  ]);
  expect(loginCookies).toEqual([expect.objectContaining({ sameSite: "Lax", secure: true, httpOnly: true, path: "/", domain: "127.0.0.1" })]);
  expect(await context.cookies()).toEqual([expect.objectContaining({ name: SESSION, sameSite: "Strict", secure: true, httpOnly: true, path: "/" })]);
  // Nothing of it is in the page's own reach.
  expect(await page.evaluate(() => [document.cookie, localStorage.length, sessionStorage.length])).toEqual(["", 0, 0]);

  // The identity token is obtained by the BFF when the browser first needs it.
  const means = () => page.evaluate(async () => (await fetch("/bff/identity/me/means")).status);
  expect(await means()).toBe(200);
});

test("a session the identity host refuses to refresh ends, and the person is asked to sign in again", async ({ page }) => {
  await page.goto("/sign-in");
  await signInButton(page).click();
  await expect(state(page, "signed-in")).toBeVisible();
  await fetch(`${STUB}/__stub/end-sessions`, { method: "POST" });
  expect(await page.evaluate(async () => (await fetch("/bff/identity/me/means")).status)).toBe(401);
  await page.reload();
  await expect(state(page, "ended")).toContainText("Votre session est terminée. Connectez-vous à nouveau.");
  await signInButton(page).click();
  await expect(state(page, "signed-in")).toBeVisible();
});

// The session cookie is `SameSite=Strict`: the first request, coming from another site, leaves it out.
test("a person signed in who follows a link from another site is still signed in", async ({ page, context }) => {
  await page.goto("/sign-in");
  await signInButton(page).click();
  await expect(state(page, "signed-in")).toBeVisible();
  await context.route(`${IDENTITY}/mail`, (route) => route.fulfill({ contentType: "text/html", body: `<a href="${WEB}/">Ouvrir</a>` }));
  await page.goto(`${IDENTITY}/mail`);
  const seen: (string | undefined)[] = [];
  page.on("request", async (request) => {
    if (request.isNavigationRequest()) seen.push((await request.allHeaders())["cookie"]);
  });
  await page.getByRole("link").click();
  await expect(state(page, "signed-in")).toBeVisible();
  expect(seen).toEqual([undefined]);
});

test("a person signed out who follows a link from another site can sign in", async ({ page, context }) => {
  await context.route(`${IDENTITY}/mail`, (route) => route.fulfill({ contentType: "text/html", body: `<a href="${WEB}/">Ouvrir</a>` }));
  await page.goto(`${IDENTITY}/mail`);
  await page.getByRole("link").click();
  await expect(state(page, "signed-out")).toBeVisible();
  await expect(signInButton(page)).toBeVisible();
});

test("the button serves again when the sign-in pages do not open", async ({ page, context }) => {
  await page.clock.install();
  await page.goto("/sign-in");
  // A 204 leaves the page where it is, as a navigation the person stops does.
  await context.route(`${IDENTITY}/connect/authorize*`, (route) => route.fulfill({ status: 204 }));
  const answered = page.waitForResponse(`${IDENTITY}/connect/authorize*`);
  await signInButton(page).click();
  await answered;
  await expect(signInButton(page)).toHaveAttribute("aria-busy", "true");
  await page.clock.fastForward(10_001);
  await expect(signInButton(page)).toHaveAttribute("aria-busy", "false");
  await context.unrouteAll();
  await signInButton(page).click();
  await expect(state(page, "signed-in")).toBeVisible();
});

test("a former attempt does not end the wait of a later one", async ({ page, context }) => {
  await page.clock.install();
  await page.goto("/sign-in");
  await context.route(`${IDENTITY}/connect/authorize*`, (route) => route.fulfill({ status: 204 }));
  const attempt = async () => {
    const answered = page.waitForResponse(`${IDENTITY}/connect/authorize*`);
    await signInButton(page).click();
    await answered;
    await expect(signInButton(page)).toHaveAttribute("aria-busy", "true");
  };
  await attempt();
  await page.clock.fastForward(6000);
  // As when the person comes back from the sign-in pages to this page as the browser kept it.
  await page.evaluate(() => window.dispatchEvent(new PageTransitionEvent("pageshow", { persisted: true })));
  await expect(signInButton(page)).toHaveAttribute("aria-busy", "false");
  await attempt();
  // 11 s after the first attempt, 5 s after the second: the time to show it is left to the page.
  await page.clock.fastForward(5000);
  await page.clock.runFor(200);
  await expect(signInButton(page)).toHaveAttribute("aria-busy", "true");
  await page.clock.fastForward(5000);
  await expect(signInButton(page)).toHaveAttribute("aria-busy", "false");
});

test("a callback with a wrong state is refused, and the person can try again", async ({ page, context }) => {
  await page.goto("/");
  await context.route(`${IDENTITY}/connect/authorize*`, (route) =>
    route.fulfill({ status: 302, headers: { location: `${WEB}/bff/sign-in/callback?code=stolen&state=${"x".repeat(43)}` } }),
  );
  await signInButton(page).click();
  await expect(page.getByText("La connexion n'a pas abouti. Réessayez.")).toBeVisible();
  expect(page.url()).toBe(`${WEB}/sign-in?issue=failed`);
  expect(await context.cookies()).toEqual([]);

  await context.unrouteAll();
  await signInButton(page).click();
  await expect(state(page, "signed-in")).toBeVisible();
});

const screens: { name: string; open: (page: Page, context: BrowserContext) => Promise<void>; primary: string[] }[] = [
  { name: "sign-in", primary: ["Se connecter"], open: async (page) => void (await page.goto("/sign-in")) },
  {
    name: "sign-in-failed",
    primary: ["Se connecter"],
    open: async (page) => {
      await page.goto("/sign-in?issue=failed");
      await expect(page.getByText("La connexion n'a pas abouti. Réessayez.")).toBeVisible();
    },
  },
  {
    name: "sign-in-no-connection",
    primary: ["Se connecter"],
    open: async (page, context) => {
      await page.goto("/sign-in");
      await page.waitForLoadState("networkidle");
      await context.setOffline(true);
      await signInButton(page).click();
      await expect(status(page)).toHaveText(NO_CONNECTION);
    },
  },
  {
    name: "sign-in-complete",
    primary: ["Continuer"],
    open: async (page) => {
      // A 204 to the navigation it makes by itself leaves the screen there, so that it can be measured.
      await page.route("**/bff/sign-in/complete", (route) => route.fulfill({ status: 204 }));
      const asked = page.waitForResponse("**/bff/sign-in/complete");
      await page.goto("/sign-in/complete", { waitUntil: "commit" });
      await asked;
    },
  },
  {
    name: "first-page-session-ended",
    primary: ["Se connecter"],
    open: async (page, context) => {
      await withEndedSession(context);
      await page.goto("/");
      await expect(state(page, "ended")).toBeVisible();
      await expect(page.locator('[data-api-status="available"]')).toBeAttached();
    },
  },
  {
    name: "first-page-signed-in",
    primary: [],
    open: async (page) => {
      await page.goto("/");
      await signInButton(page).click();
      await expect(state(page, "signed-in")).toBeVisible();
      await expect(page.locator('[data-api-status="available"]')).toBeAttached();
    },
  },
];

const sizes = [
  { size: "phone", suffix: "", viewport: { width: 390, height: 844 } },
  { size: "desktop", suffix: "-desktop", viewport: { width: 1280, height: 800 } },
];

for (const { name, open, primary, size, suffix, viewport } of screens.flatMap((screen) => sizes.map((at) => ({ ...screen, ...at })))) {
  test(`the screen ${name} meets the rules, ${size}`, async ({ page, context }, testInfo) => {
    await page.setViewportSize(viewport);
    await fetch(`${STUB}/__stub/state`, { method: "POST", body: JSON.stringify({ available: true }) });
    await open(page, context);
    await page.waitForLoadState("networkidle");
    await page.screenshot({ path: `test-results/screens/${testInfo.project.name}-${name}${suffix}.png`, fullPage: true });
    await expect(page.locator("html")).toHaveAttribute("lang", "fr");
    await expect(page.getByRole("heading", { level: 1 })).toHaveCount(1);
    await expect(page.locator('[data-slot="button"].bg-primary, a.bg-primary')).toHaveText(primary);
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

test("the browser's bundle holds neither the settings' names nor their values", () => {
  const directory = fileURLToPath(new URL("../.next/static", import.meta.url));
  const files = readdirSync(directory, { recursive: true, withFileTypes: true }).filter((entry) => entry.isFile());
  expect(files.length).toBeGreaterThan(0);
  const bundle = files.map((entry) => readFileSync(join(entry.parentPath, entry.name), "utf8")).join("\n");
  // The page's own code is in it.
  expect(bundle).toContain("/bff/sign-in");
  for (const text of ["IDENTITY_CLIENT_PRIVATE_KEY", "IDENTITY_BASE_URL", "WEB_BASE_URL", "PRIVATE KEY", "localhost:4010", "/connect/authorize"]) {
    expect(bundle.includes(text), text).toBe(false);
  }
});
