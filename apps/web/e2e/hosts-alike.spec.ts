import { type Browser, type BrowserContext, expect, type Page } from "@playwright/test";

import { STATEMENT } from "../src/lib/product";
import { axeDefects, ruleDefects, state } from "./checks";
import { openIdentityPage, ORIGIN } from "./identity-host";
import { alpha, compose, settled, targetSizes } from "./rules";
import { fromEdge, test } from "./test";

// One design on both hosts (ADR-ARCH-092): a person who signs in goes from the web application to the
// identity host's pages and back, and sees no change of header, column, control or colour. Each host has
// its own markup and stylesheet; what the browser draws is measured on both and compared.
const STUB = "http://127.0.0.1:4010";

const VIEWPORTS = [
  { name: "phone", viewport: { width: 390, height: 844 } },
  { name: "desktop", viewport: { width: 1280, height: 800 } },
];

async function setStub(data: object = {}) {
  expect((await fetch(`${STUB}/__stub/state`, { method: "POST", body: JSON.stringify(data) })).status).toBe(204);
}
test.beforeEach(() => setStub());
test.afterEach(() => setStub());

/** Both hosts, each with a page that has a title, a main action and a second one. */
const HOSTS = {
  web: {
    parts: {
      header: "header > div",
      bar: "header > div:first-child > div",
      mark: "[data-mark]",
      product: "[data-product]",
      columns: "[data-columns]",
      statement: "aside",
      claimName: "aside > div > p",
      claim: "[data-statement-title]",
      sentence: "aside > div > :nth-child(3)",
      points: "aside ul",
      point: "aside li",
      pointTitle: "aside li p",
      main: '[role="main"], main:not([role])',
      step: "[data-step]",
      title: "h1",
      primary: "main button",
      arrow: "main button svg",
      secondary: "footer button",
    },
    open: async (page: Page) => {
      await setStub({ available: false });
      await page.goto("/");
      await expect(page.getByRole("button", { name: "Vérifier à nouveau" })).toBeVisible();
      await page.waitForLoadState("networkidle");
    },
  },
  identity: {
    parts: {
      header: ".header",
      bar: ".header .content",
      mark: ".mark",
      product: ".product",
      columns: ".columns",
      statement: ".statement",
      claimName: ".claim-name",
      claim: ".claim-title",
      sentence: ".claim > :nth-child(3)",
      points: ".points",
      point: ".points li",
      pointTitle: ".point",
      main: '[role="main"], main:not([role])',
      step: ".step",
      title: "h1",
      primary: "button.primary",
      arrow: "button.primary svg",
      secondary: "button.secondary",
    },
    open: async (page: Page) => void (await openIdentityPage(page, "code")),
  },
};
type Host = keyof typeof HOSTS;
type Part = keyof (typeof HOSTS)["web"]["parts"];

const STYLES = [
  "color", "backgroundColor", "borderTopColor", "borderTopWidth", "borderRightWidth", "borderRightColor", "borderBottomWidth", "borderBottomColor", "borderRadius",
  "fontFamily", "fontSize", "fontWeight", "letterSpacing", "lineHeight",
] as const;

/** A part as drawn: its box and its styles, a line's colour only where there is a line. */
async function drawn(page: Page, host: Host, part: Part) {
  await settled(page);
  const found = await page.locator(HOSTS[host].parts[part]).first().evaluate((el, styles) => {
    const s = getComputedStyle(el);
    const { x, y, width, height } = el.getBoundingClientRect();
    const look = Object.fromEntries(styles.map((name) => [name, s[name]]));
    for (const side of ["Top", "Right", "Bottom"]) if (look[`border${side}Width`] === "0px") delete look[`border${side}Color`];
    return { x, y, width, height, look };
  }, STYLES);
  // One form for a colour, however each stylesheet writes it.
  for (const name of STYLES) if (/color$/i.test(name) && found.look[name]) found.look[name] = alpha(found.look[name]) ? compose(found.look[name]) : "none";
  return found;
}

for (const { name: size, viewport } of VIEWPORTS) {
  test.describe(size, () => {
    test.use({ viewport });

    test(`both hosts draw the same header, columns, title and controls, ${size}`, { tag: "@dark" }, async ({ page, context }) => {
      const other = await context.newPage();
      await HOSTS.web.open(page);
      await HOSTS.identity.open(other);

      const same = async (part: Part, places: ("x" | "y" | "width" | "height")[]) => {
        const [web, identity] = [await drawn(page, "web", part), await drawn(other, "identity", part)];
        expect(web.look, part).toEqual(identity.look);
        for (const place of places) expect(Math.abs(web[place] - identity[place]), `${part} ${place}: ${web[place]} / ${identity[place]}`).toBeLessThanOrEqual(0.5);
      };
      for (const part of ["header", "mark", "product"] as const) await same(part, ["x", "y", "width", "height"]);
      await same("columns", ["x", "y", "width"]);
      await same("main", ["x", "width"]);
      // Centred in height, the steps begin where their content lets them.
      await same("step", size === "phone" ? ["x", "y", "width", "height"] : ["x", "width", "height"]);
      await same("title", ["x", "width"]);
      await same("primary", ["x", "width", "height"]);
      await same("arrow", ["width", "height"]);
      await same("secondary", ["height"]);
      if (size === "desktop") {
        for (const part of ["claimName", "claim", "sentence"] as const) await same(part, ["x", "y", "width", "height"]);
        await same("statement", ["x", "y", "width"]);
        for (const part of ["points", "point", "pointTitle"] as const) await same(part, ["x", "width", "height"]);
      }
      const marks = await Promise.all([page.locator(HOSTS.web.parts.mark), other.locator(HOSTS.identity.parts.mark)].map((mark) =>
        mark.evaluate((el) => Array.from(el.children).map((bar) => ({ fill: getComputedStyle(bar).fill, form: ["x", "y", "width", "height", "rx"].map((name) => bar.getAttribute(name)) }))),
      ));
      const [web, identity] = marks.map((bars) => bars.map(({ fill, form }) => [compose(fill), ...form]));
      expect(web).toHaveLength(3);
      expect(web).toEqual(identity);
    });

    for (const host of ["web", "identity"] as const) {
      test(`the layout is the design's, ${host}, ${size}`, async ({ page }) => {
        await HOSTS[host].open(page);
        const part = (name: Part) => drawn(page, host, name);
        const [header, product, main, title, mark] = [await part("header"), await part("product"), await part("main"), await part("title"), await part("mark")];
        const desktop = size === "desktop";
        expect(header.height).toBe(64);
        expect(header.look.borderBottomWidth).toBe("1px");
        const left = desktop ? (viewport.width - 944) / 2 : 20;
        expect(mark.x).toBe(left);
        expect(main.width).toBe(desktop ? 384 : 350);
        expect([title.look.fontSize, title.look.fontWeight]).toEqual([desktop ? "32px" : "28px", "600"]);
        expect(parseFloat(title.look.letterSpacing) / parseFloat(title.look.fontSize)).toBeCloseTo(-0.02, 3);
        expect(product.look.fontFamily).toContain("Instrument Sans");
        const primary = await part("primary");
        expect([primary.width, primary.height, primary.look.fontSize]).toEqual([main.width, 36, "14px"]);

        const statement = page.locator(HOSTS[host].parts.statement);
        if (!desktop) {
          await expect(statement).toBeHidden();
          return;
        }
        const [aside, claim, columns] = [await part("statement"), await part("claim"), await part("columns")];
        expect([aside.x, main.x + main.width]).toEqual([left, left + 944]);
        expect(main.x - (aside.x + aside.width)).toBe(64);
        expect(aside.look.borderRightWidth).toBe("1px");
        expect(aside.height).toBe(columns.height);
        expect(claim.look.fontSize).toBe("34px");
        expect(parseFloat(claim.look.letterSpacing) / 34).toBeCloseTo(-0.025, 3);
        // The step's content is at mid-height.
        const { top, bottom } = await page.locator('[role="main"], main:not([role])').evaluate((el) => ({
          top: el.firstElementChild!.getBoundingClientRect().top - el.getBoundingClientRect().top,
          bottom: el.getBoundingClientRect().bottom - Array.from(el.children).at(-1)!.getBoundingClientRect().bottom,
        }));
        expect(Math.abs(top - bottom)).toBeLessThanOrEqual(1);
        // The same words on both hosts.
        const words = [STATEMENT.title, STATEMENT.invitation, ...STATEMENT.points.flatMap((point) => [point.title, point.text])];
        for (const text of words) await expect(statement.getByText(text, { exact: true })).toBeVisible();
      });
    }
  });
}

// The box of 1024px holds its margins: 40px from 64rem, 20px below.
for (const [width, content] of [[390, 350], [1023, 983], [1024, 944], [1280, 944], [1920, 944]]) {
  test(`the header and the columns hold ${content}px of content on a page ${width}px wide`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    for (const host of ["web", "identity"] as const) {
      await HOSTS[host].open(page);
      for (const part of ["bar", "columns"] as const) {
        const inner = await page.locator(HOSTS[host].parts[part]).evaluate((el) => {
          const [s, box] = [getComputedStyle(el), el.getBoundingClientRect()];
          return { left: box.left + parseFloat(s.paddingLeft), width: box.width - parseFloat(s.paddingLeft) - parseFloat(s.paddingRight) };
        });
        expect(inner, `${host} ${part}`).toEqual({ left: (width - content) / 2, width: content });
      }
    }
  });
}

/** The font a text is really drawn in, and whether it is one the page loaded. */
async function fontsOf(page: Page, selector: string) {
  const session = await page.context().newCDPSession(page);
  await session.send("DOM.enable");
  await session.send("CSS.enable");
  const { root } = await session.send("DOM.getDocument");
  const { nodeId } = await session.send("DOM.querySelector", { nodeId: root.nodeId, selector });
  const { fonts } = await session.send("CSS.getPlatformFontsForNode", { nodeId });
  return fonts.map(({ familyName, isCustomFont }) => [familyName, isCustomFont]);
}

for (const host of ["web", "identity"] as const) {
  test(`the texts are drawn in DM Sans and the titles in Instrument Sans, from the page's own origin, ${host}`, async ({ page, baseURL }) => {
    const loaded: string[] = [];
    page.on("requestfinished", (request) => request.resourceType() === "font" && loaded.push(new URL(request.url()).origin));
    await HOSTS[host].open(page);
    await page.evaluate(() => document.fonts.ready);
    const { title, step, primary } = HOSTS[host].parts;
    expect(await fontsOf(page, title)).toEqual([[expect.stringMatching(/^Instrument Sans/), true]]);
    expect(await fontsOf(page, step)).toEqual([[expect.stringMatching(/^DM Sans/), true]]);
    expect(await fontsOf(page, primary)).toEqual([[expect.stringMatching(/^DM Sans/), true]]);
    expect(loaded).toEqual(Array(2).fill(host === "web" ? new URL(baseURL!).origin : ORIGIN));
  });

  test(`a page whose fonts never come is read and used in the system's, ${host}`, { tag: "@dark" }, async ({ page }) => {
    if (host === "web") {
      await page.route("**/*.woff2", (route) => route.abort());
      await HOSTS.web.open(page);
    } else await openIdentityPage(page, "code", () => null, { fonts: false });
    expect((await fontsOf(page, "h1")).every(([, custom]) => !custom)).toBe(true);
    expect(await ruleDefects(page)).toEqual([]);
    expect(await axeDefects(page)).toEqual({ violations: [], undecidedContrast: [] });
  });

  test(`the browser's own parts follow the device's scheme, ${host}`, { tag: "@dark" }, async ({ page }, testInfo) => {
    await HOSTS[host].open(page);
    const scheme = await page.evaluate(() => getComputedStyle(document.documentElement).colorScheme);
    // The identity host accepts both and lets the device choose; the web application's theme names the one chosen.
    expect(scheme).toBe(host === "identity" ? "light dark" : testInfo.project.name);
    // What the browser draws by itself: its default text colour, of the scheme used.
    const own = await page.evaluate(() => {
      const box = document.body.appendChild(document.createElement("div"));
      box.style.color = "CanvasText";
      const colour = getComputedStyle(box).color;
      box.remove();
      return colour;
    });
    expect(own).toBe(testInfo.project.name === "dark" ? "rgb(255, 255, 255)" : "rgb(0, 0, 0)");
  });

  for (const { name: size, viewport } of [VIEWPORTS[0], { name: "wide touch screen", viewport: { width: 1280, height: 800 } }]) {
    test(`a finger is answered beyond the drawing, ${host}, ${size}`, async ({ browser, baseURL }, testInfo) => {
      await withTouch(browser, { viewport, baseURL, colorScheme: testInfo.project.name as "light" | "dark", locale: "fr-FR" }, async (page) => {
        await HOSTS[host].open(page);
        expect(await page.evaluate(() => matchMedia("(pointer: coarse)").matches)).toBe(true);
        expect(await targetSizes(page)).toEqual([]);

        // 5px under the drawing of a button: outside it, and the button is pressed.
        const pressed = async (selector: string) => {
          const button = page.locator(selector).first();
          await button.evaluate((el) => el.scrollIntoView({ block: "center" }));
          const box = (await button.boundingBox())!;
          expect(box.height).toBe(36);
          await button.evaluate((el) => el.addEventListener("click", (event) => { event.preventDefault(); event.stopImmediatePropagation(); el.setAttribute("data-pressed", ""); }, { capture: true, once: true }));
          await page.touchscreen.tap(box.x + box.width / 2, box.y + box.height + 5);
          await expect(button).toHaveAttribute("data-pressed", "");
        };
        await pressed(HOSTS[host].parts.primary);
        await pressed(HOSTS[host].parts.secondary);

        if (host === "identity") {
          const field = page.locator("#code");
          expect((await field.boundingBox())!.height).toBe(36);
          await expect(field).toHaveCSS("font-size", viewport.width < 1024 ? "16px" : "14px");
          // The label, over the whole width of the field, gives it the focus.
          await page.locator("input:not([type=hidden])").evaluate((el) => (el as HTMLElement).blur());
          const label = (await page.locator("label").boundingBox())!;
          await page.touchscreen.tap(label.x + label.width - 5, label.y + 4);
          await expect(page.locator("#code")).toBeFocused();
        }
      });
    });
  }
}

test("the account's menu answers a finger over 48px, 8px apart, on a wide touch screen", async ({ browser, baseURL }) => {
  await withTouch(browser, { viewport: { width: 1280, height: 800 }, baseURL }, async (page) => {
    await setStub({ person: "none" });
    await page.goto("/");
    await page.getByRole("button", { name: "Se connecter" }).tap();
    const account = page.getByRole("button", { name: "Votre compte" });
    await expect(account).toBeVisible();
    await page.waitForLoadState("networkidle");
    expect(await targetSizes(page)).toEqual([]);
    const box = (await account.boundingBox())!;
    await page.touchscreen.tap(box.x + box.width / 2, box.y + box.height + 5);
    await expect(page.getByRole("menuitem")).toHaveCount(2);
    expect(await targetSizes(page)).toEqual([]);
    // Behind the menu a press only closes it, which is why the page is not measured there.
    await page.touchscreen.tap(200, 600);
    await expect(page.getByRole("menuitem")).toHaveCount(0);
    await account.tap();
    await page.getByRole("menuitem", { name: "Se déconnecter" }).tap();
    await expect(state(page, "signed-out")).toBeVisible();
  });
});

async function withTouch(browser: Browser, options: Parameters<Browser["newContext"]>[0], run: (page: Page) => Promise<void>) {
  const context: BrowserContext = await browser.newContext({ ...options, hasTouch: true, isMobile: true, extraHTTPHeaders: fromEdge(test.info().testId) });
  try {
    await run(await context.newPage());
  } finally {
    await context.close();
  }
}
