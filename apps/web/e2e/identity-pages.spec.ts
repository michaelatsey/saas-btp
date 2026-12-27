import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

import { expect, type Locator, type Page, test } from "@playwright/test";

import { axeDefects, ruleDefects } from "./checks";
import { alpha, compose, contrast, focusIndicatorRatio, interactive, settled, surfaceBehind } from "./rules";

// The identity host's pages (ADR-ARCH-091), which no .NET test opens in a browser: the files of
// ./identity-pages/ are what the host serves, written and held to it by its own suite
// (IdentityPagesFixtureTests). They are served here at an origin of their own, each with the
// Content-Security-Policy the host gives it, in light and dark (the two projects), on a phone and on a desktop.
const FOLDER = new URL("./identity-pages/", import.meta.url);
const file = (name: string) => readFileSync(fileURLToPath(new URL(name, FOLDER)), "utf8");
const PAGES = JSON.parse(file("pages.json")) as Array<{ name: string; path: string; contentSecurityPolicy: string }>;
const REGISTRY = fileURLToPath(new URL("../../../design/registry.json", import.meta.url));
const { light, dark } = JSON.parse(readFileSync(REGISTRY, "utf8")).items[0].cssVars as Record<"light" | "dark", Record<string, string>>;

const ORIGIN = "https://identity.example.test";
const WIDGET = "https://challenges.cloudflare.com/turnstile/v0/api.js";
// In place of Cloudflare's widget: an empty box of its size. The real one is looked at on staging.
const WIDGET_STAND_IN = `for (const place of document.querySelectorAll(".cf-turnstile")) {
  const box = place.appendChild(document.createElement("div"));
  box.style.width = "300px";
  box.style.height = "65px";
}`;

const VIEWPORTS = [
  { name: "phone", viewport: { width: 390, height: 844 } },
  { name: "desktop", viewport: { width: 1280, height: 800 } },
];

type Status = "neutral" | "success" | "warning" | "destructive";
const WORDS: Record<Status, string> = { neutral: "", success: "", warning: "Attention", destructive: "Erreur" };

/** What each page offers and tells: its buttons, the primary one first, and its message, by status and text. */
const EXPECTED: Record<string, { heading: string; buttons: string[]; message?: [Status, string] }> = {
  contact: { heading: "Connexion", buttons: ["Recevoir un code"] },
  "contact-refused": { heading: "Connexion", buttons: ["Recevoir un code"], message: ["destructive", "Ce contact n'est pas utilisable : saisissez un numéro de téléphone mobile ou une adresse e-mail."] },
  "contact-wait": { heading: "Connexion", buttons: ["Recevoir un code"], message: ["warning", "Trop de demandes de code. Réessayez après le 11/01/2027 à 11:00 GMT."] },
  "contact-stopped": { heading: "Connexion", buttons: ["Recevoir un code"], message: ["success", "La récupération est arrêtée. Votre compte n'a pas changé."] },
  "contact-nothing-to-stop": { heading: "Connexion", buttons: ["Recevoir un code"], message: ["neutral", "Il n'y a rien à arrêter."] },
  code: { heading: "Connexion", buttons: ["Valider", "Demander un nouveau code"] },
  "code-refused": { heading: "Connexion", buttons: ["Valider", "Demander un nouveau code"], message: ["destructive", "Le code est incorrect. Saisissez-le à nouveau."] },
  creation: { heading: "Connexion", buttons: ["Créer le compte", "Ne pas créer"] },
  declined: { heading: "Connexion", buttons: ["Utiliser un autre contact"] },
  suspended: { heading: "Connexion", buttons: ["Arrêter la récupération", "Utiliser un autre contact"], message: ["warning", "Une récupération de ce compte est en cours, et ce contact est suspendu jusqu'à sa fin. Si vous n'en êtes pas à l'origine, vous pouvez l'arrêter maintenant."] },
  "took-effect": { heading: "Récupération déjà effectuée", buttons: ["Utiliser un autre contact"], message: ["warning", "Cette récupération a déjà pris effet. Si vous ne la reconnaissez pas, contactez l'opérateur au +2252722204000 ou à operateur@saasbtp.ci pour la contester. Si vous n'avez plus aucun contact de ce compte, demandez-lui une récupération assistée."] },
  "second-contact-offer": { heading: "Connexion", buttons: ["Ajouter", "Plus tard"], message: ["warning", "Votre compte n'a qu'un numéro de téléphone. Quiconque détient ce numéro peut se connecter à votre compte, et si vous le perdez, seule la récupération assistée par l'opérateur vous y ramènera. Ajoutez une adresse e-mail ou un second numéro. Vous pouvez aussi créer des codes de secours, qui ne dépendent d'aucun numéro."] },
  "second-contact": { heading: "Connexion", buttons: ["Recevoir un code", "Plus tard"] },
  "second-contact-refused": { heading: "Connexion", buttons: ["Recevoir un code", "Plus tard"], message: ["destructive", "Ce contact appartient déjà à un autre compte : il n'a pas été ajouté."] },
  "second-code": { heading: "Connexion", buttons: ["Valider", "Demander un nouveau code", "Plus tard"] },
  "second-code-refused": { heading: "Connexion", buttons: ["Valider", "Demander un nouveau code", "Plus tard"], message: ["destructive", "Le code est incorrect. Saisissez-le à nouveau."] },
  "no-longer-valid": { heading: "Connexion", buttons: [], message: ["warning", "Cette demande de connexion n'est plus valable. Recommencez depuis l'application."] },
  check: { heading: "Vérification", buttons: ["Continuer"] },
  "check-refused": { heading: "Vérification", buttons: ["Continuer"], message: ["destructive", "La vérification a échoué. Réessayez."] },
  assisted: { heading: "Récupération assistée", buttons: ["Valider"] },
  "assisted-refused": { heading: "Récupération assistée", buttons: ["Valider"], message: ["destructive", "Le code est incorrect. Saisissez-le à nouveau."] },
  "assisted-expired": { heading: "Récupération assistée", buttons: ["Valider"], message: ["warning", "Le code a expiré. Demandez-en un nouveau."] },
  "assisted-locked": { heading: "Récupération assistée", buttons: ["Valider"], message: ["warning", "Trop de codes incorrects. Réessayez après le 11/01/2027 à 11:00 GMT."] },
  "assisted-new-contact-refused": { heading: "Récupération assistée", buttons: [], message: ["destructive", "Ce nouveau contact ne peut pas servir à une récupération."] },
  "assisted-recorded": { heading: "Récupération assistée", buttons: [], message: ["success", "Votre demande est enregistrée. Si elle concerne un compte, elle prendra effet dans 7 jours, sauf si elle est arrêtée. Connectez-vous alors avec ce nouveau contact."] },
};

type Answer = { outcome: string; heading: string | null; text: string; acceptsFactorCode: boolean };
const answer = (outcome: string, text: string, more: Partial<Answer> = {}): Answer => ({ outcome, heading: null, text, acceptsFactorCode: false, ...more });
const PENDING = answer("pending", "");
const WAIT = "Réessayez après le 11/01/2027 à 11:00 GMT.";

/** Serves the page `name` as the host does; `post` answers the stop page's posts, null for a failure with no body. */
async function open(page: Page, name: string, post: (path: string) => Promise<Answer | null> | Answer | null = () => null) {
  const served = PAGES.find((p) => p.name === name)!;
  const requests: string[] = [];
  await page.addInitScript(() => {
    const violations: string[] = [];
    (window as unknown as { __violations: string[] }).__violations = violations;
    document.addEventListener("securitypolicyviolation", (e) => violations.push(`${e.effectiveDirective} ${e.blockedURI}`));
  });
  await page.route("**/*", async (route) => {
    const request = route.request();
    const url = new URL(request.url());
    requests.push(request.url());
    if (request.url() === WIDGET) return route.fulfill({ contentType: "text/javascript", body: WIDGET_STAND_IN });
    if (url.origin !== ORIGIN) return route.abort();
    if (request.method() === "POST") {
      const answered = await post(url.pathname);
      return answered ? route.fulfill({ json: answered }) : route.fulfill({ status: 500 });
    }
    if (url.pathname === "/pages.css") return route.fulfill({ contentType: "text/css; charset=utf-8", body: file("pages.css") });
    if (url.pathname === "/stop/page.js") return route.fulfill({ contentType: "text/javascript; charset=utf-8", body: file("stop-page.js") });
    if (url.pathname === served.path)
      return route.fulfill({
        contentType: "text/html; charset=utf-8",
        headers: { "Content-Security-Policy": served.contentSecurityPolicy },
        body: file(`${name}.html`),
      });
    return route.fulfill({ status: 404 });
  });
  await page.goto(`${ORIGIN}${served.path}${name === "stop" ? "#secret" : ""}`);
  return requests;
}

/** Every rendered text at 4.5:1 against what it is drawn on, whatever its size (rule 2). */
async function textDefects(page: Page): Promise<string[]> {
  await settled(page);
  const defects: string[] = [];
  let measured = 0;
  for (const element of await page.locator("body *").locator("visible=true").all()) {
    const drawn = await element.evaluate((el) => {
      const text = Array.from(el.childNodes).filter((n) => n.nodeType === Node.TEXT_NODE).map((n) => n.textContent!.trim()).join("");
      const s = getComputedStyle(el);
      return { text: el instanceof HTMLInputElement ? el.value : text, colour: s.color, fill: s.backgroundColor };
    });
    if (!drawn.text) continue;
    measured++;
    const behind = await surfaceBehind(element);
    const surface = alpha(drawn.fill) > 0 ? compose(drawn.fill, [behind]) : behind;
    const ratio = contrast(compose(drawn.colour, [surface]), surface);
    if (ratio < 4.5) defects.push(`text below 4.5:1: ${drawn.text} ${ratio.toFixed(2)} (${drawn.colour} on ${surface})`);
  }
  expect(measured).toBeGreaterThan(1);
  return defects;
}

/** The buttons the page shows: the first is the one primary action, the others are secondary (rule 6). */
async function expectButtons(page: Page, buttons: string[]) {
  const shown = page.locator("button").locator("visible=true");
  await expect(shown).toHaveCount(buttons.length);
  await expect(page.locator("button.primary").locator("visible=true")).toHaveText(buttons.slice(0, 1));
  expect((await page.locator("button.secondary").locator("visible=true").allTextContents()).sort()).toEqual(buttons.slice(1).sort());
}

/** The statuses the page shows, each by its colours, its icon and its word (rule 5). */
async function expectStatuses(page: Page, vars: Record<string, string>, statuses: Status[]) {
  await expect(page.locator("[data-status-icon]").locator("visible=true")).toHaveCount(statuses.length);
  for (const status of statuses) {
    const drawing = page.locator(`[data-status="${status}"]`).locator("visible=true");
    await expect(drawing).toHaveText(WORDS[status]);
    const colours = (target: Locator) => target.evaluate((el) => ({ colour: getComputedStyle(el).color, surface: getComputedStyle(el).backgroundColor }));
    const message = drawing.locator("..");
    await expect(message.locator("p")).not.toBeEmpty();
    expect(compose((await colours(drawing)).colour)).toBe(compose(vars[status === "neutral" ? "foreground" : status]));
    expect(compose((await colours(message)).surface)).toBe(compose(vars[status === "neutral" ? "muted" : `${status}-subtle`]));
    expect(compose((await colours(message.locator("p"))).colour)).toBe(compose(vars.foreground));
  }
}

/** Every check of a page as it stands. */
async function expectRules(page: Page, scheme: "light" | "dark", requests: string[]) {
  const vars = { ...light, ...(scheme === "dark" ? dark : {}) };
  expect(compose(await page.evaluate(() => getComputedStyle(document.body).backgroundColor))).toBe(compose(vars.background));
  expect(await ruleDefects(page)).toEqual([]);
  expect(await textDefects(page)).toEqual([]);

  await page.evaluate(() => (document.activeElement as HTMLElement | null)?.blur());
  for (const control of await interactive(page).all()) {
    await control.focus();
    await page.keyboard.press("Shift+Tab");
    await page.keyboard.press("Tab");
    await expect(control).toBeFocused();
    const { ratio, detail } = await focusIndicatorRatio(control);
    expect(ratio, detail).toBeGreaterThanOrEqual(3);
  }
  expect(await axeDefects(page)).toEqual({ violations: [], undecidedContrast: [] });

  // The host's own origin and the widget's script only, and nothing the page's own policy refuses.
  expect(requests.filter((url) => new URL(url).origin !== ORIGIN && url !== WIDGET)).toEqual([]);
  expect(await page.evaluate(() => (window as unknown as { __violations: string[] }).__violations)).toEqual([]);
}

test("every page the identity host's suite writes is checked here", () => {
  expect(PAGES.map((p) => p.name).sort()).toEqual([...Object.keys(EXPECTED), "stop"].sort());
});

for (const { name: size, viewport } of VIEWPORTS) {
  test.describe(size, () => {
    test.use({ viewport });

    for (const [name, expected] of Object.entries(EXPECTED)) {
      test(`the identity host's page ${name} meets the rules, ${size}`, async ({ page }, testInfo) => {
        const scheme = testInfo.project.name as "light" | "dark";
        const requests = await open(page, name);
        await page.waitForLoadState("load");
        await page.screenshot({ path: `test-results/screens/identity/${name}-${size}-${scheme}.png`, fullPage: true });

        await expect(page.locator("html")).toHaveAttribute("lang", "fr");
        await expect(page.getByRole("heading", { level: 1 })).toHaveText(expected.heading);
        await expectButtons(page, expected.buttons);
        if (!expected.buttons.length) await expect(page.locator("form")).toHaveCount(0);
        await expectStatuses(page, { ...light, ...(scheme === "dark" ? dark : {}) }, expected.message ? [expected.message[0]] : []);
        if (expected.message) {
          const text = page.locator(".message > p");
          await expect(text).toBeVisible();
          await expect(text).toHaveText(expected.message[1]);
        }
        await expectRules(page, scheme, requests);

        // Text twice as large, as a person may set it: the longest word still breaks inside the page.
        await page.evaluate(() => (document.documentElement.style.fontSize = "200%"));
        expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
      });
    }

    test(`the identity host's pages are laid out for a ${size}`, async ({ page }) => {
      await open(page, "contact");
      const [brand, step] = [(await page.locator(".brand").boundingBox())!, (await page.locator("main").boundingBox())!];
      await expect(page.locator(".product")).toHaveText("Rocelis");
      if (size === "desktop") {
        await expect(page.getByText("Suivez vos chantiers au même endroit")).toBeVisible();
        expect(step.x).toBeGreaterThanOrEqual(brand.x + brand.width);
      } else {
        await expect(page.getByText("Suivez vos chantiers au même endroit")).toBeHidden();
        expect(step.y).toBeGreaterThanOrEqual(brand.y + brand.height);
      }
    });

    // The stop page's own script, on the answers of the host.
    const STOP = "Arrêter la récupération";
    const SEND = "Recevoir un code d'arrêt";
    const TOOK_EFFECT = "Cette récupération a déjà pris effet le 11/01/2027 à 11:00 GMT. Si vous ne la reconnaissez pas, contactez l'opérateur au +2252722204000 ou à operateur@saasbtp.ci pour la contester. Si vous n'avez plus aucun contact de ce compte, demandez-lui une récupération assistée.";
    const OUTCOMES: Array<{ answer: Answer; status: Status; over?: boolean }> = [
      { answer: answer("code_sent", "Un code d'arrêt a été envoyé. Il expire dans 10 minutes."), status: "success" },
      { answer: answer("code_not_sent", "Le code n'a pas pu être envoyé. Réessayez."), status: "destructive" },
      { answer: answer("wrong_code", "Le code est incorrect. Saisissez-le à nouveau."), status: "destructive" },
      { answer: answer("expired_code", "Le code a expiré. Demandez-en un nouveau."), status: "warning" },
      { answer: answer("too_soon", `Trop de demandes de code. ${WAIT}`), status: "warning" },
      { answer: answer("factor_waits", `Trop de codes incorrects. ${WAIT}`), status: "warning" },
      { answer: answer("stopped", "La récupération est arrêtée. Votre compte n'a pas changé."), status: "success", over: true },
      { answer: answer("took_effect", TOOK_EFFECT, { heading: "Récupération déjà effectuée" }), status: "warning", over: true },
      { answer: answer("nothing_to_stop", "Il n'y a rien à arrêter."), status: "neutral", over: true },
    ];

    async function expectStop(page: Page, scheme: "light" | "dark", requests: string[], name: string, text: string, statuses: Status[], buttons: string[]) {
      await expect(page.locator("#stop-status")).toHaveText(text);
      await page.screenshot({ path: `test-results/screens/identity/stop-${name}-${size}-${scheme}.png`, fullPage: true });
      await expectStatuses(page, { ...light, ...(scheme === "dark" ? dark : {}) }, statuses);
      await expectButtons(page, buttons);
      await expectRules(page, scheme, requests);
    }

    for (const { answer: outcome, status, over } of OUTCOMES) {
      test(`the stop page meets the rules once answered ${outcome.outcome}, ${size}`, async ({ page }, testInfo) => {
        const scheme = testInfo.project.name as "light" | "dark";
        // A refusal is shown first, so that nothing of it may stay beside the answer.
        const refused = answer("wrong_code", "Le code est incorrect. Saisissez-le à nouveau.");
        const answers: Answer[] = [PENDING, refused, outcome];
        const requests = await open(page, "stop", () => answers.shift() ?? null);
        await expect(page.getByRole("button", { name: SEND })).toBeVisible();
        for (const shown of [refused, outcome]) {
          await page.getByLabel("Code d'arrêt").fill("12345678");
          await page.getByRole("button", { name: STOP }).click();
          await expect(page.locator("#stop-status")).toHaveText(shown.text);
        }

        const heading = page.getByRole("heading", { level: 1 });
        if (outcome.outcome === "nothing_to_stop") await expect(heading).toHaveCount(0);
        else await expect(heading).toHaveText(outcome.heading ?? STOP);
        await expect(page.locator("#stop-lead")).toBeVisible({ visible: !over });
        await expect(page.locator("#stop-forms")).toBeVisible({ visible: !over });
        await expectStop(page, scheme, requests, outcome.outcome, outcome.text, [status], over ? [] : [STOP, SEND]);
      });
    }

    for (const factor of [false, true]) {
      test(`the stop page of a pending recovery meets the rules, ${factor ? "with" : "without"} a factor, ${size}`, async ({ page }, testInfo) => {
        const requests = await open(page, "stop", () => ({ ...PENDING, acceptsFactorCode: factor }));
        await expect(page.getByRole("heading", { level: 1 })).toHaveText(STOP);
        await expect(page.locator("#stop-lead")).toBeVisible();
        const buttons = [STOP, SEND, ...(factor ? ["Arrêter avec un code de secours"] : [])];
        await expectStop(page, testInfo.project.name as "light" | "dark", requests, factor ? "pending-factor" : "pending", "", [], buttons);
      });
    }

    test(`the stop page meets the rules while it opens, then without an answer, ${size}`, async ({ page }, testInfo) => {
      const scheme = testInfo.project.name as "light" | "dark";
      const opening = /^Ouverture en cours\. /;
      const waiting: Array<(value: Answer | null) => void> = [];
      const requests = await open(page, "stop", () => new Promise<Answer | null>((resolve) => waiting.push(resolve)));
      await expect.poll(() => waiting.length).toBe(1);
      await expect(page.locator("#stop-status")).toHaveText(opening);
      await page.screenshot({ path: `test-results/screens/identity/stop-opening-${size}-${scheme}.png`, fullPage: true });
      const vars = { ...light, ...(scheme === "dark" ? dark : {}) };
      await expectStatuses(page, vars, ["neutral"]);
      await expectButtons(page, []);
      await expectRules(page, scheme, requests);

      waiting.shift()!(null);
      await expectStop(page, scheme, requests, "failed", "Une erreur est survenue. Réessayez.", ["destructive"], ["Réessayer"]);

      // Asked again: opening, as at first.
      await page.getByRole("button", { name: "Réessayer" }).click();
      await expect(page.locator("#stop-status")).toHaveText(opening);
      await expectStatuses(page, vars, ["neutral"]);
      await expect.poll(() => waiting.length).toBe(1);
      waiting.shift()!(PENDING);
      await expect(page.locator("#stop-status")).toBeEmpty();

      // A refusal's drawing goes as soon as the next post leaves.
      const stop = page.getByRole("button", { name: STOP });
      await page.getByLabel("Code d'arrêt").fill("12345678");
      await stop.click();
      await expect.poll(() => waiting.length).toBe(1);
      waiting.shift()!(answer("wrong_code", "Le code est incorrect. Saisissez-le à nouveau."));
      await expectStatuses(page, vars, ["destructive"]);
      await stop.click();
      await expect.poll(() => waiting.length).toBe(1);
      await expect(stop).toBeDisabled();
      await expectStatuses(page, vars, []);
      waiting.shift()!(null);
      await expect(page.locator("#stop-status")).toHaveText("Une erreur est survenue. Réessayez.");
      await expectStatuses(page, vars, ["destructive"]);
    });
  });
}
