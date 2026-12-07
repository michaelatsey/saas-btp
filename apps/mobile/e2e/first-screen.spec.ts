import { readFileSync } from "node:fs";
import { join } from "node:path";

import { AxeBuilder } from "@axe-core/playwright";
import { expect, type Locator, type Page, type Route, test } from "@playwright/test";
import { formatHex, parse, toGamut } from "culori";

// The web application's measurements of the field interface rules, reused as they are.
import {
  boundaryRatio,
  clippedText,
  compose,
  contrast,
  focusIndicatorRatio,
  horizontalOverflow,
  interactive,
  settled,
  surfaceBehind,
  targetSizes,
  textSizes,
} from "../../web/e2e/rules";

// The test address the web export is built with (package.json, export:web).
const API = "http://127.0.0.1:4011";
const REGISTRY = join(__dirname, "../../../design/registry.json");
const item = JSON.parse(readFileSync(REGISTRY, "utf8")).items.find((i: { name: string }) => i.name === "saas-btp-theme");
const toRgb = toGamut("rgb", "oklch");
const themeColour = (scheme: "light" | "dark", key: string) => formatHex(toRgb(parse(item.cssVars[scheme][key])!));

const BADGES = ["status-service", "status-connection", "status-sync"];

type Answer = "available" | "unavailable" | "held";
type Connection = "online" | "offline" | "unknown";

const SERVICE_WORD = { available: "Disponible", unavailable: "Indisponible", held: "Vérification en cours" };
const CONNECTION_WORD = { online: "Connecté au réseau", offline: "Hors connexion", unknown: "Vérification de la connexion" };

/** Answers the API's ping as the test asks: ok, 503, or not at all until released. */
async function answerApi(page: Page, answer: Answer) {
  const held: Route[] = [];
  await page.route(`${API}/**`, async (route) => {
    const headers = { "Access-Control-Allow-Origin": "*", "Content-Type": "application/json" };
    if (answer === "held") return void held.push(route);
    await route.fulfill(
      answer === "available" ? { status: 200, headers, body: '{"status":"ok"}' } : { status: 503, headers, body: '{"status":"unavailable"}' },
    );
  });
  return held;
}

/**
 * Opens the first screen with the API answering as asked and the connection in the given state.
 * NetInfo's web implementation reads `navigator.onLine`, again on each `change` event of
 * `navigator.connection` where the browser has one, as Chromium does. Offline is Playwright's network
 * emulation, set once the screen has read the service, so the page and the API's answer still load,
 * followed by the `change` event, which the emulation does not fire. Not known yet is a browser that
 * reports no `onLine` value, which NetInfo passes on as `isConnected` undefined, as a phone does
 * before its platform answers.
 */
async function open(page: Page, answer: Answer, connection: Connection = "online") {
  if (connection === "unknown") {
    await page.addInitScript(() => Object.defineProperty(Navigator.prototype, "onLine", { configurable: true, get: () => undefined }));
  }
  const held = await answerApi(page, answer);
  await page.goto("/");
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Bienvenue");
  await expect(page.getByTestId("status-service")).toContainText(SERVICE_WORD[answer]);
  if (connection === "offline") {
    await page.context().setOffline(true);
    await page.evaluate(() => (navigator as Navigator & { connection?: EventTarget }).connection?.dispatchEvent(new Event("change")));
  }
  await expect(page.getByTestId("status-connection")).toContainText(CONNECTION_WORD[connection]);
  if (connection === "offline") await expect(page.getByText("Vous pouvez continuer à travailler.")).toBeVisible();
  return held;
}

/** An icon's drawn colour: the computed stroke of its SVG shapes (lucide draws strokes, no fill). */
async function iconStrokeRatio(icon: Locator): Promise<{ ratio: number; detail: string }> {
  await settled(icon.page());
  const surface = await surfaceBehind(icon);
  const strokes = await icon.evaluate((svg) =>
    Array.from(svg.querySelectorAll("path, circle, line, polyline, rect")).map((shape) => getComputedStyle(shape).stroke),
  );
  if (!strokes.length) return { ratio: 0, detail: "no shape drawn" };
  const ratios = strokes.map((s) => contrast(compose(s, [surface]), surface));
  return { ratio: Math.min(...ratios), detail: `${strokes.join(" | ")} on ${surface}` };
}

/** The field application's additions (design/field-interface-rules.md, "The field application"). */
async function fieldDefects(page: Page): Promise<string[]> {
  const defects: string[] = [];
  const viewport = page.viewportSize()!;
  const action = page.getByRole("button", { name: "Vérifier à nouveau" });
  const box = (await action.boundingBox())!;
  const container = (await page.getByTestId("bottom-actions").boundingBox())!;
  if (box.height < 56) defects.push(`primary action under 56 high: ${box.height}`);
  if (Math.abs(box.width - (container.width - 32)) > 1) defects.push(`primary action not full width: ${box.width} in ${container.width}`);
  if (container.y + container.height < viewport.height - 1) defects.push(`primary action not at the bottom: ends at ${container.y + container.height}`);
  const content = (await page.getByTestId("content").boundingBox())!;
  if (box.y < content.y + content.height - 1) defects.push("primary action not below the content");
  for (const icon of await page.locator('[data-testid$="-icon"]').all()) {
    const b = (await icon.boundingBox())!;
    if (b.width !== 24 || b.height !== 24) defects.push(`icon not 24: ${b.width}x${b.height}`);
  }
  const small = await page.evaluate(() =>
    Array.from(document.body.querySelectorAll<HTMLElement>("*"))
      .filter((el) => el.checkVisibility({ visibilityProperty: true }))
      .filter((el) => Array.from(el.childNodes).some((n) => n.nodeType === Node.TEXT_NODE && n.textContent?.trim()))
      .filter((el) => parseFloat(getComputedStyle(el).fontSize) < 18)
      .map((el) => `${el.textContent?.trim()} (${getComputedStyle(el).fontSize})`),
  );
  for (const s of small) defects.push(`text under 18px: ${s}`);
  return defects;
}

/** Every rule a tool can check on the screen as it stands. */
async function ruleDefects(page: Page): Promise<string[]> {
  const defects = [
    ...(await horizontalOverflow(page)),
    ...(await clippedText(page)),
    ...(await targetSizes(page)),
    ...(await textSizes(page)),
    ...(await fieldDefects(page)),
  ];
  for (const control of await interactive(page).all()) {
    const name = (await control.textContent())?.trim();
    const atRest = await boundaryRatio(control);
    if (atRest.ratio < 3) defects.push(`boundary at rest below 3:1: ${name} ${atRest.ratio.toFixed(2)} (${atRest.detail})`);
    await control.hover();
    const hovered = await boundaryRatio(control);
    if (hovered.ratio < 3) defects.push(`boundary on hover below 3:1: ${name} ${hovered.ratio.toFixed(2)} (${hovered.detail})`);
    await page.mouse.move(0, 0);
  }
  for (const icon of await page.locator('[data-testid$="-icon"]').all()) {
    const { ratio, detail } = await iconStrokeRatio(icon);
    if (ratio < 3) defects.push(`status icon below 3:1: ${ratio.toFixed(2)} (${detail})`);
  }
  return defects;
}

/**
 * A still copy of the page, taken the moment the checking state shows, as apps/web's screen test does
 * for its pending state: the match and the copy happen in the same task, so the copy is that state,
 * whatever the machine's speed, and readApiStatus's 3s timeout cannot end it while the checks run.
 * Its scripts are removed; react-native-web inserts its rules through the CSSOM, so they are written
 * into the copy as a stylesheet. It is served at the page's own origin.
 */
async function frozen(page: Page): Promise<Page> {
  const copy = await page.waitForFunction(() => {
    const status = document.querySelector('[data-testid="status-service"]');
    if (!status?.textContent?.includes("Vérification en cours")) return null;
    const rules = Array.from(document.styleSheets).flatMap((sheet) => Array.from(sheet.cssRules).map((r) => r.cssText));
    const root = document.documentElement.cloneNode(true) as HTMLElement;
    root.querySelectorAll("script, style").forEach((s) => s.remove());
    const style = document.createElement("style");
    style.textContent = rules.join("\n");
    root.querySelector("head")!.appendChild(style);
    return `<!DOCTYPE html>${root.outerHTML}`;
  });
  const html = (await copy.jsonValue()) as string;
  const still = await page.context().newPage();
  const url = new URL("/__frozen", page.url()).href;
  await still.route(url, (route) => route.fulfill({ contentType: "text/html; charset=utf-8", body: html }));
  await still.goto(url);
  return still;
}

async function axeDefects(page: Page) {
  await settled(page);
  const axe = await new AxeBuilder({ page }).withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"]).analyze();
  return { violations: axe.violations, undecidedContrast: axe.incomplete.filter((r) => r.id === "color-contrast") };
}

// Each service state online, then each other connection state with the service available.
const CASES = [
  { name: "service-available", state: "available", connection: "online" },
  { name: "service-unavailable", state: "unavailable", connection: "online" },
  { name: "service-checking", state: "held", connection: "online" },
  { name: "connection-offline", state: "available", connection: "offline" },
  { name: "connection-unknown", state: "available", connection: "unknown" },
] as const;

for (const { name, state, connection } of CASES) {
  test(`the first screen meets the rules, ${name.replace("-", " ")}`, async ({ page: live }, testInfo) => {
    const scheme = testInfo.project.name as "light" | "dark";
    const held = await open(live, state, connection);
    // The checking state is measured on its still copy; the others on the live page.
    const page = state === "held" ? await frozen(live) : live;

    await page.screenshot({ path: `test-results/screens/${scheme}-${name}.png`, fullPage: true });

    await expect(page.locator("html")).toHaveAttribute("lang", "fr");
    await expect(page.getByTestId("config-error")).toHaveCount(0);

    // The theme's values for this scheme, converted from the registry item.
    const screenBackground = await page.getByTestId("content").evaluate((el) => {
      for (let n: Element | null = el; n; n = n.parentElement) {
        const c = getComputedStyle(n).backgroundColor;
        if (c !== "rgba(0, 0, 0, 0)") return c;
      }
      return "";
    });
    expect(compose(screenBackground)).toBe(themeColour(scheme, "background"));
    const action = page.getByRole("button", { name: "Vérifier à nouveau" });
    expect(compose(await action.evaluate((el) => getComputedStyle(el).backgroundColor))).toBe(themeColour(scheme, "primary"));

    // Each status by its colour, an icon and a French word.
    for (const badge of BADGES) {
      await expect(page.getByTestId(`${badge}-icon`)).toHaveCount(1);
      await expect(page.getByTestId(badge)).not.toHaveText("");
    }
    await expect(page.getByTestId("status-sync")).toContainText("Synchronisation pas encore active");

    // One primary action.
    await expect(page.getByRole("button")).toHaveCount(1);

    expect(await ruleDefects(page)).toEqual([]);

    // The primary action's focus indicator, reached by the keyboard. It is drawn by the live page's
    // focus handler, the same in every service state: measured on the live states.
    if (state !== "held") {
      await page.keyboard.press("Tab");
      await expect(action).toBeFocused();
      const focus = await focusIndicatorRatio(action);
      expect(focus.ratio, focus.detail).toBeGreaterThanOrEqual(3);
    }

    expect(await axeDefects(page)).toEqual({ violations: [], undecidedContrast: [] });
    // What was measured is the state the test names; offline, the primary action stays usable.
    await expect(page.getByTestId("status-service")).toContainText(SERVICE_WORD[state]);
    await expect(page.getByTestId("status-connection")).toContainText(CONNECTION_WORD[connection]);
    if (connection === "offline") await expect(action).not.toHaveAttribute("aria-disabled", "true");
    if (state === "held") {
      await expect(page.getByTestId("primary-action-busy-icon")).toHaveCount(1);
      await expect(action).toHaveAttribute("aria-busy", "true");
      await page.close();
    }
    for (const route of held) await route.abort();
  });
}

test("the primary action reads the service again", async ({ page }) => {
  let available = false;
  await page.route(`${API}/**`, (route) =>
    route.fulfill({
      status: available ? 200 : 503,
      headers: { "Access-Control-Allow-Origin": "*", "Content-Type": "application/json" },
      body: available ? '{"status":"ok"}' : "{}",
    }),
  );
  await page.goto("/");
  await expect(page.getByTestId("status-service")).toContainText("Indisponible");
  available = true;
  await page.getByRole("button", { name: "Vérifier à nouveau" }).click();
  await expect(page.getByTestId("status-service")).toContainText("Disponible");
});

test("an icon stroke below 3:1 fails the rules", async ({ page }) => {
  await open(page, "available");
  // The service icon drawn in its badge's own background: no visible icon.
  const background = await page.getByTestId("status-service").evaluate((el) => getComputedStyle(el).backgroundColor);
  await page.addStyleTag({ content: `[data-testid="status-service-icon"] * { stroke: ${background} !important; }` });
  const defects = await ruleDefects(page);
  expect(defects.some((d) => d.startsWith("status icon below 3:1"))).toBe(true);
});
