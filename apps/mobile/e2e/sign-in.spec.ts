import { expect, test } from "@playwright/test";

import { compose, focusIndicatorRatio } from "../../web/e2e/rules";
import { axeDefects, goOffline, ruleDefects, screenBackground, themeColour } from "./rules";

// The sign-in screen as the web renderer draws it. A browser has no Custom Tabs and no secure store:
// a sign-in that starts there fails when its request cannot be kept, which is the failure shown here.
// What the screen does with a return is proved by tests/session/ and tests/app/sign-in.test.tsx.
const OFFLINE = "La connexion à votre compte demande du réseau. Réessayez une fois connecté.";
const FAILED = "La connexion n’a pas abouti. Réessayez.";

const CASES = [
  { name: "at-rest", message: undefined },
  { name: "offline", message: OFFLINE },
  { name: "failed", message: FAILED },
] as const;

for (const { name, message } of CASES) {
  test(`the sign-in screen meets the rules, ${name.replace("-", " ")}`, async ({ page, context }, testInfo) => {
    const scheme = testInfo.project.name as "light" | "dark";
    // `expo serve` has one page, at `/`: it is given at this address too, so the screen stands alone.
    await page.route("**/sign-in", async (route) => route.fulfill({ response: await route.fetch({ url: new URL("/", route.request().url()).href }) }));
    await page.goto("/sign-in");
    await expect(page.getByRole("heading", { level: 1 })).toHaveText("Se connecter");
    await page.waitForLoadState("networkidle");
    const asked: string[] = [];
    page.on("request", (request) => asked.push(request.url()));
    const action = page.getByTestId("bottom-actions").getByRole("button", { name: "Se connecter" });
    if (name === "offline") await goOffline(page);
    if (message) {
      await action.click();
      await expect(page.getByRole("alert")).toHaveText(message);
    } else {
      await expect(page.getByRole("alert")).toHaveCount(0);
    }
    await page.mouse.move(0, 0);
    await page.screenshot({ path: `test-results/screens/${scheme}-sign-in-${name}.png`, fullPage: true });

    expect(await screenBackground(page)).toBe(themeColour(scheme, "background"));
    expect(compose(await action.evaluate((el) => getComputedStyle(el).backgroundColor))).toBe(themeColour(scheme, "primary"));
    await expect(page.getByTestId("status-connection")).toContainText(name === "offline" ? "Hors connexion" : "Connecté au réseau");
    // One primary action, and a secondary one that leaves the screen.
    await expect(page.getByRole("button")).toHaveCount(2);
    expect(await ruleDefects(page, action)).toEqual([]);
    const leave = page.getByRole("button", { name: "Revenir à l’accueil" });
    for (const reached of [leave, action]) {
      await reached.focus();
      const focus = await focusIndicatorRatio(reached);
      expect(focus.ratio, focus.detail).toBeGreaterThanOrEqual(3);
    }
    expect(await axeDefects(page)).toEqual({ violations: [], undecidedContrast: [] });

    // No page opened, nothing sent.
    expect(context.pages()).toHaveLength(1);
    expect(asked).toEqual([]);
  });
}

test("the first screen leads to the sign-in screen, and back", async ({ page }) => {
  await page.goto("/");
  await page.getByRole("button", { name: "Se connecter" }).click();
  await expect(page.getByText("Vous allez saisir votre numéro de téléphone")).toBeVisible();
  await page.getByRole("button", { name: "Revenir à l’accueil" }).click();
  await expect(page.getByRole("heading", { name: "Bienvenue" })).toBeVisible();
});
