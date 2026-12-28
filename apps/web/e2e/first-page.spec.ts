import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

import { expect, type Page, test } from "@playwright/test";

import { axeDefects, ruleDefects } from "./checks";
import { alpha, clippedText, compose, contrast, focusIndicatorRatio, horizontalOverflow, lineLengths, iconRatio, interactive, settled, textSizes } from "./rules";

const STUB = "http://127.0.0.1:4010";
const REGISTRY = fileURLToPath(new URL("../../../design/registry.json", import.meta.url));
const item = JSON.parse(readFileSync(REGISTRY, "utf8")).items[0] as {
  cssVars: { light: Record<string, string>; dark: Record<string, string> };
};

// How long the stub waits before answering, when a test needs the page while it waits: under
// readApiStatus's 3s timeout. The checks never race it: they run on a frozen copy (see `frozen`).
const SLOW_MS = 2500;

async function setApi(available: boolean, delayMs = 0) {
  const res = await fetch(`${STUB}/__stub/state`, { method: "POST", body: JSON.stringify({ available, delayMs }) });
  expect(res.status).toBe(204);
}

/**
 * A still copy of the page, taken the moment `selector` matches: the match and the copy happen in the
 * same task, so the copy is that state, whatever the machine's speed. Its scripts are removed, so
 * nothing changes it afterwards; it is served at the application's own origin, where its stylesheets
 * load as they do for the page, and the checks then take as long as they need. The theme class
 * next-themes set on <html> is in the copy.
 */
async function frozen(page: Page, selector: string): Promise<Page> {
  const copy = await page.waitForFunction((sel) => {
    if (!document.querySelector(sel)) return null;
    const root = document.documentElement.cloneNode(true) as HTMLElement;
    root.querySelectorAll("script").forEach((s) => s.remove());
    return `<!DOCTYPE html>${root.outerHTML}`;
  }, selector);
  const html = (await copy.jsonValue()) as string;
  const still = await page.context().newPage();
  const url = new URL("/__frozen", page.url()).href;
  await still.route(url, (route) => route.fulfill({ contentType: "text/html; charset=utf-8", body: html }));
  await still.goto(url);
  return still;
}

function offOrigin(requests: string[], baseURL: string | undefined): string[] {
  const origin = new URL(baseURL!).origin;
  return requests.filter((url) => /^https?:/.test(url) && new URL(url).origin !== origin);
}

/** The page, loaded and hydrated, with every request the browser made. */
async function open(page: Page, expected: "available" | "unavailable") {
  const requests: string[] = [];
  page.on("request", (r) => requests.push(r.url()));
  await page.goto("/");
  await expect(page.locator(`[data-api-status="${expected}"]`)).toBeAttached();
  await page.waitForLoadState("networkidle");
  return requests;
}

for (const state of ["available", "unavailable"] as const) {
  test(`the first page meets the rules, API ${state}`, async ({ page, baseURL }, testInfo) => {
    const scheme = testInfo.project.name as "light" | "dark";
    await setApi(state === "available");
    const requests = await open(page, state);

    await page.screenshot({ path: `test-results/screens/${scheme}-api-${state}.png`, fullPage: true });

    // French first, and the theme's tokens in use for this scheme.
    await expect(page.locator("html")).toHaveAttribute("lang", "fr");
    await expect(page.getByRole("heading", { level: 1 })).toHaveText("Bienvenue");
    expect(await page.evaluate(() => document.documentElement.classList.contains("dark"))).toBe(scheme === "dark");
    const vars = scheme === "light" ? item.cssVars.light : { ...item.cssVars.light, ...item.cssVars.dark };
    const body = await page.evaluate(() => getComputedStyle(document.body).backgroundColor);
    expect(compose(body)).toBe(compose(vars.background));
    // The line under the header is a decorative separator, not a control's edge.
    const separator = await page.getByRole("banner").locator("> div").first().evaluate((el) => getComputedStyle(el).borderBottomColor);
    expect(compose(separator)).toBe(compose(vars.divider));

    // The service's state is shown when something is wrong only, by its colour, an icon and a French word.
    const status = page.locator(`[data-api-status="${state}"]`);
    await expect(page.getByRole("contentinfo").locator("[data-status-icon]")).toHaveCount(state === "available" ? 0 : 1);
    await expect(status).toContainText(state === "available" ? "Le service répond." : "Indisponible");
    const shown = (await status.boundingBox())!;
    expect(shown.height > 1).toBe(state === "unavailable");

    // One primary action; reading the service again, offered when it does not answer, is a secondary one.
    const others = state === "available" ? [] : ["Vérifier à nouveau"];
    await expect(page.locator('[data-slot="button"].bg-primary')).toHaveText(["Se connecter"]);
    await expect(page.locator('[data-slot="button"]:not(.bg-primary)')).toHaveText(others);
    await expect(page.getByRole("button")).toHaveCount(1 + others.length);

    expect(await ruleDefects(page)).toEqual([]);

    // The focus indicator of each target, reached by the keyboard.
    await expect(page.getByRole("heading", { level: 1 })).toBeFocused();
    for (const control of await interactive(page).all()) {
      await page.keyboard.press("Tab");
      await expect(control).toBeFocused();
      const { ratio, detail } = await focusIndicatorRatio(control);
      expect(ratio, detail).toBeGreaterThanOrEqual(3);
    }

    // Automated accessibility check: no violation, and no colour contrast axe could not decide.
    expect(await axeDefects(page)).toEqual({ violations: [], undecidedContrast: [] });

    // The browser calls the web application's server only (ADR-ARCH-059 decision 3).
    expect(offOrigin(requests, baseURL)).toEqual([]);
  });
}

test("the focus ring stands apart from the button it surrounds", async ({ page }) => {
  await setApi(true);
  await open(page, "available");
  const button = page.getByRole("button", { name: "Se connecter" });
  await page.keyboard.press("Tab");
  while (!(await button.evaluate((el) => el === document.activeElement))) await page.keyboard.press("Tab");
  await settled(page);
  const { fill, shadow } = await button.evaluate((el) => {
    const s = getComputedStyle(el);
    return { fill: s.backgroundColor, shadow: s.boxShadow };
  });
  // The rings drawn around the button, from the closest to its fill: "<colour> <x> <y> <blur> <spread>".
  const rings = shadow
    .split(/,(?![^(]*\))/)
    .map((layer) => ({ colour: layer.match(/[a-z]+\([^)]*\)/)![0], spread: parseFloat(layer.trim().split(/\s+/).at(-1)!) }))
    .filter(({ colour, spread }) => alpha(colour) > 0 && spread > 0)
    .sort((a, b) => a.spread - b.spread)
    .map(({ colour }) => compose(colour));
  // A gap, then the ring: each at 3:1 against what it touches, so the ring is never read as the button's edge.
  expect(rings, shadow).toHaveLength(2);
  const [gap, ring] = rings;
  expect(contrast(gap, compose(fill)), `gap ${gap} on ${fill}`).toBeGreaterThanOrEqual(3);
  expect(contrast(ring, gap), `ring ${ring} on ${gap}`).toBeGreaterThanOrEqual(3);
});

test("the page while the API is being read meets the rules", async ({ page, baseURL }, testInfo) => {
  const scheme = testInfo.project.name as "light" | "dark";
  const requests: string[] = [];
  page.on("request", (r) => requests.push(r.url()));
  await setApi(true, SLOW_MS);
  await page.goto("/", { waitUntil: "commit" });

  // The waiting state, frozen as the browser showed it.
  const still = await frozen(page, '[data-api-status="pending"]');
  still.on("request", (r) => requests.push(r.url()));
  const pending = still.locator('[data-api-status="pending"]');
  await expect(pending).toContainText("Vérification en cours");
  expect(await still.evaluate(() => document.documentElement.classList.contains("dark"))).toBe(scheme === "dark");

  await still.screenshot({ path: `test-results/screens/${scheme}-api-pending.png`, fullPage: true });
  // Nothing says that something is wrong before it is known.
  await expect(still.getByRole("contentinfo").locator("[data-status-message]")).toHaveCount(0);
  const { width, height } = still.viewportSize()!;
  await still.setViewportSize({ width: 1280, height: 800 });
  expect([...(await horizontalOverflow(still)), ...(await clippedText(still)), ...(await textSizes(still)), ...(await lineLengths(still))]).toEqual([]);
  await still.setViewportSize({ width, height });
  expect([...(await horizontalOverflow(still)), ...(await clippedText(still)), ...(await textSizes(still)), ...(await lineLengths(still))]).toEqual([]);
  // The same automated accessibility check as the final states, on the waiting state.
  expect(await axeDefects(still)).toEqual({ violations: [], undecidedContrast: [] });
  await still.close();

  // The live page then shows the answer.
  await expect(page.locator('[data-api-status="available"]')).toBeAttached();
  await page.waitForLoadState("networkidle");
  expect(offOrigin(requests, baseURL)).toEqual([]);
});

test("the service is read again on request, through the web application's server only", async ({ page, baseURL }) => {
  await setApi(false);
  const requests = await open(page, "unavailable");
  await setApi(true, SLOW_MS);
  const button = page.getByRole("button", { name: "Vérifier à nouveau" });
  await button.click();

  // While it reads: the button says so, and its spinning icon stays at 3:1, measured on the page
  // frozen the moment the button is busy.
  const still = await frozen(page, '[data-slot="button"][aria-busy="true"]');
  const { ratio, detail } = await iconRatio(still.locator('[data-slot="button"][aria-busy="true"] svg'));
  expect(ratio, detail).toBeGreaterThanOrEqual(3);
  await still.close();

  await expect(page.locator('[data-api-status="available"]')).toBeAttached();
  await expect(page.locator('[data-api-status="available"]')).toContainText("Le service répond.");
  await expect(button).toHaveCount(0);
  await page.waitForLoadState("networkidle");
  expect(offOrigin(requests, baseURL)).toEqual([]);
});

test("a control boundary below 3:1 fails the rules", async ({ page }) => {
  await setApi(true);
  await open(page, "available");
  // The button drawn in the page's own colour, with no border: no visible edge.
  await page.addStyleTag({
    content: '[data-slot="button"] { background-color: var(--background) !important; border-color: transparent !important; }',
  });
  const defects = await ruleDefects(page);
  expect(defects.some((d) => d.startsWith("boundary at rest below 3:1"))).toBe(true);
  expect(defects.some((d) => d.startsWith("boundary on hover below 3:1"))).toBe(true);
});
