import { type Browser, expect, type Page, test } from "@playwright/test";

import { ruleDefects } from "./checks";
import { boundaryRatio, clippedText, focusIndicatorRatio, interactive, itemFocusDefects, lineLengths, statusIconRatios, targetSizes, textSizes } from "./rules";

// The rules' measurements on small fixed pages, so that each one is shown to find what it must find
// and to leave alone what it must leave alone. Run in both projects; the theme does not matter here.

test("a fixed-position control is measured like any other", async ({ page }) => {
  await page.setContent(`<html lang="fr"><body>
    <button style="position: fixed; bottom: 0; left: 0; width: 120px; height: 36px; font-size: 12px">Valider</button>
    </body></html>`);
  expect(await targetSizes(page)).toEqual([expect.stringContaining("target under 48x48: Valider")]);
  expect(await textSizes(page)).toEqual([expect.stringContaining("text under 14px: Valider")]);
});

test("text hidden for screen readers on purpose is not a clipped label", async ({ page }) => {
  await page.setContent(`<html lang="fr"><body>
    <button style="width: 48px; height: 48px">X<span style="position: absolute; width: 1px; height: 1px; padding: 0; margin: -1px; overflow: hidden; clip: rect(0, 0, 0, 0); white-space: nowrap; border: 0">Fermer la fenêtre</span></button>
  </body></html>`);
  expect(await clippedText(page)).toEqual([]);
});

test("a label cut off by an ancestor that clips is a clipped label", async ({ page }) => {
  await page.setContent(`<html lang="fr"><body>
    <div style="width: 120px; overflow: hidden">
      <p style="display: inline-flex; white-space: nowrap; margin: 0">Indisponible depuis ce matin</p>
    </div></body></html>`);
  expect(await clippedText(page)).toEqual([expect.stringContaining("Indisponible depuis ce matin")]);
});

// A style change starts a CSS transition: a measurement taken while it runs reads a colour on its way,
// which depends on how fast the machine is. Each measurement waits for the page's transitions first.
test("a boundary is measured as it ends up, not while its transition runs", async ({ page }) => {
  await page.setContent(`<html lang="fr"><body style="background: #ffffff">
    <button style="width: 200px; height: 48px; border: 0; background-color: #000000; transition: background-color 600ms linear">Valider</button>
    </body></html>`);
  const button = page.locator("button");
  await button.evaluate((el) => (el.style.backgroundColor = "#ffffff"));
  expect((await boundaryRatio(button)).ratio).toBeLessThan(1.05);
});

test("a focus indicator is measured as it ends up, not while its transition runs", async ({ page }) => {
  await page.setContent(`<html lang="fr"><body style="background: #ffffff">
    <button style="width: 200px; height: 48px; border: 0; background: #000; color: #fff; outline: 3px solid #000000; transition: outline-color 600ms linear">Valider</button>
    </body></html>`);
  const button = page.locator("button");
  await button.evaluate((el) => (el.style.outlineColor = "#ffffff"));
  expect((await focusIndicatorRatio(button)).ratio).toBeLessThan(1.05);
});

// What answers the finger (rule 1): a 36px button, its area extended or not by a pseudo-element.
const control = (style: string, area = "") => `<html lang="fr"><head><style>
  body { margin: 0; padding: 100px 20px }
  button { display: block; position: relative; width: 200px; height: 36px; padding: 0; border: 0 }
  button::after { content: ""; position: absolute; left: 0; right: 0; top: 50%; height: ${area || "36px"}; transform: translateY(-50%) }
  ${style}</style></head><body>`;

test("an area extended to 48px answers, whatever the size drawn", async ({ page }) => {
  await page.setContent(`${control("", "48px")}<button>Valider</button>`);
  expect(await targetSizes(page)).toEqual([]);
});

test("a drawing of 36px with no more area fails, and so does an area another element covers", async ({ page }) => {
  await page.setContent(`${control("")}<button>Valider</button>`);
  expect(await targetSizes(page)).toEqual(["target under 48x48: Valider (200.00x36.00)"]);
  await page.setContent(`${control("p { position: absolute; top: 134px; left: 0; width: 400px; height: 20px; margin: 0 }", "48px")}<button>Valider</button><p></p>`);
  // 40px are left of it, and the pixel that touches the cover answers for the cover.
  expect(await targetSizes(page)).toEqual(["target under 48x48: Valider (200.00x39.02)"]);
});

test("two areas closer than 8px fail, although their drawings are further apart", async ({ page }) => {
  const two = (gap: number) => `${control(`button + button { margin-top: ${gap}px }`, "48px")}<button>Valider</button><button>Plus tard</button>`;
  await page.setContent(two(18));
  expect(await targetSizes(page)).toEqual(["targets closer than 8px: Valider / Plus tard"]);
  await page.setContent(two(20));
  expect(await targetSizes(page)).toEqual([]);
  // The same between two pixels.
  for (const [gap, defects] of [[18, 1], [20, 0]]) {
    await page.setContent(two(gap).replace("padding: 100px", "padding: 100.6px"));
    expect(await targetSizes(page)).toHaveLength(defects);
  }
});

// The limits as they are, on a whole pixel and between two.
for (const top of [100, 100.3, 100.59375]) {
  const at = (html: string) => html.replace("padding: 100px", `padding: ${top}px`);

  test(`48px passes and just under fails, in height and in width, ${top}px down the page`, async ({ page }) => {
    for (const [size, passes] of [[48, true], [47.96875, false], [47.75, false], [47.5, false]] as const) {
      await page.setContent(at(`${control("", `${size}px`)}<button>Valider</button>`));
      expect(await targetSizes(page), `${size}px high`).toEqual(passes ? [] : [`target under 48x48: Valider (200.00x${size.toFixed(2)})`]);
      await page.setContent(at(`${control(`button { width: ${size}px }`, "48px")}<button>Valider</button>`));
      expect(await targetSizes(page), `${size}px wide`).toEqual(passes ? [] : [`target under 48x48: Valider (${size.toFixed(2)}x48.00)`]);
    }
  });

  test(`8px apart passes and just under fails, one above or beside the other, ${top}px down the page`, async ({ page }) => {
    for (const [gap, passes] of [[8, true], [7.96875, false], [7.75, false], [7.5, false]] as const) {
      const defects = passes ? [] : ["targets closer than 8px: Valider / Plus tard"];
      // Each area extends 6px above and below its drawing.
      await page.setContent(at(`${control(`button + button { margin-top: ${gap + 12}px }`, "48px")}<button>Valider</button><button>Plus tard</button>`));
      expect(await targetSizes(page), `${gap}px above`).toEqual(defects);
      await page.setContent(at(`${control(`body { display: flex } button { width: 100px } button + button { margin-left: ${gap}px }`, "48px")}<button>Valider</button><button>Plus tard</button>`));
      expect(await targetSizes(page), `${gap}px beside`).toEqual(defects);
    }
  });
}

test("a control below the first screen is measured too, and the page is left where it was", async ({ page }) => {
  await page.setContent(`${control("div { height: 3000px } button + button { margin-top: 10px }")}<div></div><button>Valider</button><button>Plus tard</button>`);
  expect(await targetSizes(page)).toEqual(["target under 48x48: Valider (200.00x36.00)", "target under 48x48: Plus tard (200.00x36.00)"]);
  expect(await page.evaluate(() => window.scrollY)).toBe(0);
  await page.setContent(`${control("div { height: 3000px } button + button { margin-top: 18px }", "48px")}<div></div><button>Valider</button><button>Plus tard</button>`);
  expect(await targetSizes(page)).toEqual(["targets closer than 8px: Valider / Plus tard"]);
});

test("a control that answers nowhere is a defect, unless its part is inert or it is disabled", async ({ page }) => {
  const hidden = "div { position: fixed; inset: 0 }";
  await page.setContent(`${control(hidden, "48px")}<button>Valider</button><div></div>`);
  expect(await targetSizes(page)).toEqual(["target that does not answer: Valider"]);
  await page.setContent(`${control(hidden, "48px")}<main inert><button>Valider</button></main><div></div>`);
  expect(await targetSizes(page)).toEqual([]);
  // A disabled one is measured by its box.
  await page.setContent(`${control("button { height: 48px } button + button { height: 36px; margin-top: 20px }")}<button disabled>Valider</button><button disabled>Plus tard</button>`);
  expect(await targetSizes(page)).toEqual(["target under 48x48: Plus tard (200.00x36.00)"]);
});

test("a control hidden from a screen reader alone is still measured, since it still takes a press", async ({ page }) => {
  await page.setContent(`${control("")}<div aria-hidden="true"><button>Valider</button></div>`);
  expect(await targetSizes(page)).toEqual(["target under 48x48: Valider (200.00x36.00)"]);
});

test("the page is left out behind a modal menu only", async ({ page }) => {
  const [behind, item, trigger] = ["Valider", "Plus tard", "Compte"].map((name) => `target under 48x48: ${name} (200.00x36.00)`);
  const screen = (expanded: boolean, rest: string) =>
    `${control("button { display: block; margin-top: 20px } [data-base-ui-inert] { position: fixed; inset: 0 } [role=menu], [aria-haspopup] { position: relative; z-index: 1 }")}<button>Valider</button><button aria-haspopup="menu" aria-expanded="${expanded}">Compte</button>${rest}`;
  const menu = (hidden = "") => `<div role="menu" ${hidden}><button role="menuitem">Plus tard</button></div>`;
  const backdrop = (inert = "") => `<div role="presentation" data-base-ui-inert ${inert}></div>`;
  // Kept hidden, then not modal, then closing: the page still answers.
  await page.setContent(screen(false, menu("hidden")));
  expect(await targetSizes(page)).toEqual([behind, trigger]);
  await page.setContent(screen(true, menu()));
  expect(await targetSizes(page)).toEqual([behind, trigger, item]);
  await page.setContent(screen(false, backdrop("inert") + menu("hidden")));
  expect(await targetSizes(page)).toEqual([behind, trigger]);
  await page.setContent(screen(true, backdrop() + menu()));
  expect(await targetSizes(page)).toEqual([item]);
});

test("the page is left out behind a modal popover only, whose options are measured", async ({ page }) => {
  const screen = (rest: string) =>
    `${control("button { display: block; margin-top: 20px } [data-base-ui-inert] { position: fixed; inset: 0 } [data-slot=popover-content] { position: relative; z-index: 1; margin-top: 20px } [role=option] { width: 200px; height: 36px }")}<div role="dialog"><button>Valider</button></div>${rest}`;
  const popover = (state = "data-open") => `<div><div role="dialog" data-slot="popover-content" ${state}><div role="listbox"><div role="option">Cocody</div></div></div></div>`;
  const backdrop = '<div role="presentation" data-base-ui-inert></div>';
  const [behind, option] = ["Valider", "Cocody"].map((name) => `target under 48x48: ${name} (200.00x36.00)`);
  // Not modal, then open over a dialog, then closed.
  await page.setContent(screen(popover()));
  expect(await targetSizes(page)).toEqual([behind, option]);
  await page.setContent(screen(backdrop + popover()));
  expect(await targetSizes(page)).toEqual([option]);
  await page.setContent(screen(popover("hidden")));
  expect(await targetSizes(page)).toEqual([behind]);
  // Not modal, over a dialog that is: the backdrop is the dialog's, whose controls still answer.
  const dialog = `${backdrop}<div role="dialog" style="position: relative; z-index: 1"><button>Plus tard</button></div>`;
  await page.setContent(screen(dialog + popover()));
  expect(await targetSizes(page)).toContain("target under 48x48: Plus tard (200.00x36.00)");
  expect(await targetSizes(page)).toContain(option);
});

test("a field's area is its own and its label's", async ({ page }) => {
  const field = (inset: string) => `${control(`p { position: relative; margin: 0 } label { display: block; height: 20px } label::after { content: ""; position: absolute; inset: ${inset} }
    input { position: relative; z-index: 1; box-sizing: border-box; width: 200px; height: 20px; font-size: 16px }`)}<p><label for="code">Code</label><input id="code"></p>`;
  await page.setContent(field("0 0 -8px"));
  expect(await targetSizes(page)).toEqual([]);
  await page.setContent(field("0"));
  expect(await targetSizes(page)).toEqual([expect.stringContaining("target under 48x48: code")]);
});

/** A page 1280px wide, under a finger or under a mouse. */
async function wide(browser: Browser, hasTouch: boolean, run: (page: Page) => Promise<void>) {
  const context = await browser.newContext({ viewport: { width: 1280, height: 800 }, hasTouch, isMobile: hasTouch });
  try {
    const page = await context.newPage();
    expect(await page.evaluate(() => matchMedia("(pointer: coarse)").matches)).toBe(hasTouch);
    await run(page);
  } finally {
    await context.close();
  }
}

test("from 64rem, 48px is for a finger and 24px for a mouse", async ({ browser }) => {
  await wide(browser, true, async (page) => {
    await page.setContent(`${control("")}<button>Valider</button>`);
    expect(await targetSizes(page)).toEqual(["target under 48x48: Valider (200.00x36.00)"]);
  });
  await wide(browser, false, async (page) => {
    await page.setContent(`${control("")}<button>Valider</button>`);
    expect(await targetSizes(page)).toEqual([]);
    await page.setContent(`${control("button { height: 20px }", "20px")}<button>Valider</button>`);
    expect(await targetSizes(page)).toEqual(["target under 24x24: Valider (200.00x20.00)"]);
  });
});

test("a field's text is 16px below 64rem, and never below 14px", async ({ page }) => {
  const field = (size: number) => `<html lang="fr"><body><input style="font-size: ${size}px"></body></html>`;
  await page.setContent(field(14));
  expect(await textSizes(page)).toEqual([expect.stringContaining("input text under 16px")]);
  await page.setViewportSize({ width: 1280, height: 800 });
  expect(await textSizes(page)).toEqual([]);
  await page.setContent(field(13));
  expect(await textSizes(page)).toEqual([expect.stringContaining("input text under 14px")]);
});

test("a line of more than 75 characters fails", async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  const text = (width: string) => `<html lang="fr"><body><p style="width: ${width}; font: 16px monospace">${"chantier ".repeat(30)}</p></body></html>`;
  await page.setContent(text("80ch"));
  expect((await lineLengths(page)).length).toBeGreaterThan(0);
  await page.setContent(text("75ch"));
  expect(await lineLengths(page)).toEqual([]);
  // One line of three texts, then the same words in two blocks.
  const [start, end] = ["constat ".repeat(5), "action ".repeat(6)];
  await page.setContent(`<html lang="fr"><body><p>${start}<strong>${end}</strong>${start}</p></body></html>`);
  expect(await lineLengths(page)).toHaveLength(1);
  await page.setContent(`<html lang="fr"><body><p>${start}</p><p><strong>${end}</strong></p></body></html>`);
  expect(await lineLengths(page)).toEqual([]);
});

// What may be drawn without an edge, a menu's items and the side menu's entries, and only while it is so drawn (rule 2).
test("a control without a visible edge fails, unless it is a menu's entry drawn as one", async ({ page }) => {
  const screen = (inside: string) => `<html lang="fr"><head><style>
    :root { --accent: #e8e6e0; --sidebar-accent: #e9e7e1 }
    body { background: #faf9f6; margin: 0; padding: 60px } nav, [role=menu] { display: flex; flex-direction: column; gap: 20px }
    button, a, [role] > * { box-sizing: border-box; display: block; width: 200px; height: 48px; border: 0; background: none; color: #111; font-size: 16px }
    </style></head><body><nav>${inside}</nav></body></html>`;
  const edges = async (inside: string) => {
    await page.setContent(screen(inside));
    return (await ruleDefects(page)).filter((defect) => defect.startsWith("boundary at rest"));
  };
  const refused = [expect.stringContaining("boundary at rest below 3:1: Constats")];
  const FAINT = "border: 1px solid #e0ddd5";
  const entry = (style = "") => `<button data-slot="sidebar-menu-button" style="${style}">Constats</button>`;
  const radio = (style = "") => `<div role="menu"><button role="menuitemradio" aria-checked="true" style="${style}">Constats</button></div>`;

  expect(await edges(entry())).toEqual([]);
  expect(await edges(entry("background: var(--sidebar-accent)"))).toEqual([]);
  expect(await edges(radio("background: var(--accent)"))).toEqual([]);
  // Any other control of a menu's landmark is measured.
  expect(await edges(`<button style="${FAINT}">Constats</button>`)).toEqual(refused);
  expect(await edges(`<a href="#" style="${FAINT}">Constats</a>`)).toEqual(refused);
  expect(await edges("<button>Constats</button>")).toEqual(refused);
  // So is an entry with an edge, or a fill that is not a menu's.
  for (const one of [entry, radio]) {
    expect(await edges(one(FAINT))).toEqual(refused);
    expect(await edges(one("background: #f0ede5"))).toEqual(refused);
  }
});

test("a menu's entry without an edge keeps every other measure", async ({ page }) => {
  await page.setContent(`${control("button { width: 60px; overflow: hidden; white-space: nowrap }")}<button data-slot="sidebar-menu-button">Actions correctives</button>`);
  expect(await targetSizes(page)).toHaveLength(1);
  expect(await clippedText(page)).toHaveLength(1);
  await page.locator("button").focus();
  await page.locator("button").evaluate((el) => (el.style.outline = "none"));
  expect((await focusIndicatorRatio(page.locator("button"))).ratio).toBe(0);
});

test("behind a modal dialog the page is left out, and the dialog's controls are measured", async ({ page }) => {
  await page.setContent(`${control("[data-base-ui-inert] { position: fixed; inset: 0 } [role=dialog] { position: relative; z-index: 1 }")}<button>Valider</button>
    <div role="presentation" data-base-ui-inert></div><div role="dialog" data-open><button>Constats</button></div>`);
  expect(await targetSizes(page)).toEqual(["target under 48x48: Constats (200.00x36.00)"]);
});

test("a target in a part that scrolls is measured at every place it can take, and nowhere outside that part", async ({ page }) => {
  const menu = (gap: number) => `${control("[data-list] { height: 100px; overflow-y: auto } button { display: block; height: 48px }")}
    <div data-list><button>Constats</button><div style="height: 60px"></div><button>Rapports</button><div style="height: 40px"></div></div>
    <button style="margin-top: ${gap}px">Votre compte</button>`;
  // « Rapports » is first under the edge of the list, where « Votre compte » is: a finger never meets both there.
  for (const scrolled of [0, 40]) {
    for (const [gap, near] of [[8, []], [3, ["targets closer than 8px: Rapports / Votre compte"]]] as const) {
      await page.setContent(menu(gap));
      await page.locator("[data-list]").evaluate((list, top) => list.scrollTo(0, top), scrolled);
      // Scrolling takes « Rapports » to the edge, and never « Constats », which is already as low as it goes.
      expect(await targetSizes(page)).toEqual(near);
    }
  }
});

test("a page after signing in is held to 24px, whatever the pointer, and any other page to 48px", async ({ page }) => {
  const at = async (role: string, size: number) => {
    await page.setContent(`<main data-slot="sidebar-inset" ${role}><button style="all: unset; display: block; font-size: 12px; width: ${size}px; height: ${size}px">A</button></main>`);
    return [...(await targetSizes(page)), ...(await textSizes(page))];
  };
  expect(await at("", 24)).toEqual([]);
  expect(await at("", 23)).toEqual(["target under 24x24: A (23.00x23.00)"]);
  expect(await at('role="none"', 24)).toEqual(["target under 48x48: A (24.00x24.00)", "text under 14px: A (12px)"]);
});

test("the edge of the side menu is let narrow only beside the button that does the same", async ({ page }) => {
  const BUTTON = "all: unset; display: block; width: 40px; height: 40px";
  const at = async (role: string, trigger: string) => {
    await page.setContent(`<div><button data-slot="sidebar-rail" tabindex="-1" aria-label="Bord" style="${BUTTON}; width: 16px"></button></div>
      <main data-slot="sidebar-inset" ${role}><button ${trigger} style="${BUTTON}">Menu</button></main>`);
    return (await targetSizes(page)).filter((defect) => defect.includes("Bord"));
  };
  expect(await at("", 'data-slot="sidebar-trigger"')).toEqual([]);
  expect(await at("", "")).toEqual([expect.stringContaining("target under 24x24: Bord (16.00x")]);
  expect(await at('role="none"', 'data-slot="sidebar-trigger"')).toContainEqual(expect.stringContaining("target under 48x48: Bord (16.00x"));
  await expect(interactive(page)).toHaveText(["Menu"]);
});

test("the menu folded to its icons may leave a text out, never cut one", async ({ page }) => {
  const at = async (state: string, left: number, style = "") => {
    await page.setContent(`<div data-slot="sidebar" data-collapsible="${state}"><a href="#" style="display: block; position: relative; overflow: hidden; width: 32px; height: 32px">
      <span style="position: absolute; left: ${left}px; white-space: nowrap; ${style}">Sécurité</span></a></div>`);
    return clippedText(page);
  };
  expect(await at("icon", 32)).toEqual([]);
  expect(await at("icon", 24)).toEqual([expect.stringContaining("text cut off by an ancestor: Sécurité")]);
  expect(await at("icon", 0, "opacity: 0")).toEqual([]);
  // Open, a text that is wholly outside is a defect as everywhere.
  expect(await at("", 32)).toEqual([expect.stringContaining("text cut off by an ancestor: Sécurité")]);
});

test("a long company's name may end by an ellipsis in the side menu, and nowhere else", async ({ page }) => {
  const at = async (place: string, style: string) => {
    await page.setContent(`<div ${place}><div data-menu-company><p style="width: 100px; overflow: hidden; white-space: nowrap; ${style}">${"Constructions ".repeat(8)}</p></div></div>`);
    return [...(await clippedText(page)), ...(await lineLengths(page))];
  };
  expect(await at("data-side-menu", "text-overflow: ellipsis")).toEqual([]);
  expect(await at("data-side-menu", "")).toHaveLength(2);
  expect(await at("", "text-overflow: ellipsis")).toHaveLength(2);
});

test("an item's focus drawn by its background is seen, in the theme's colour, with its text readable", async ({ page }) => {
  const at = async (style: string) => {
    await page.setContent(`<style>:root { --accent: #efeeea } [role=menu] { background: #fff } button { color: #15191f; background: none; border: 0 } button:focus { ${style} }</style>
      <div role="menu"><button role="menuitem">Langue</button></div>`);
    await page.locator("button").focus();
    return itemFocusDefects(page.locator("button"));
  };
  expect(await at("background: var(--accent)")).toEqual([]);
  expect(await at("")).toEqual([expect.stringContaining("not drawn by accent"), expect.stringContaining("the colour of the menu")]);
  expect(await at("background: var(--accent); color: #a0a0a0")).toEqual([expect.stringContaining("text under 4.5:1")]);
  await page.locator("button").blur();
  expect(await itemFocusDefects(page.locator("button"))).toContain("not focused: Langue");
});

// A status icon: a drawing of its own colour, over the surface of the message that holds it.
const icon = (colour: string) => `<svg data-status-icon="" width="24" height="24" style="color: ${colour}"></svg>`;

// React removes a former message an instant after the new one is there: an icon can go at any point of the measurement.
test("the status icons are measured each time on a page that adds and removes one without end", async ({ page }) => {
  await page.setContent(`<html lang="fr"><body style="background: #ffffff"><p>${icon("#111111")}</p><p>${icon("#cccccc")}</p></body></html>`);
  await page.evaluate(() => {
    const [message] = Array.from(document.querySelectorAll("p"));
    const former = message.firstElementChild!;
    const turn = () => {
      if (former.isConnected) former.remove();
      else message.append(former);
      setTimeout(turn, 1);
    };
    turn();
  });
  for (let time = 1; time <= 20; time++) {
    expect(await ruleDefects(page), `measurement ${time}`).toEqual([expect.stringContaining("status icon below 3:1: 1.61 (rgb(204, 204, 204) on #ffffff)")]);
  }
});

test("a status icon below 3:1 on the surface right behind it is a defect, and one from 3:1 is not", async ({ page }) => {
  const on = (surface: string, colour: string) => `<p style="background: ${surface}">${icon(colour)}</p>`;
  await page.setContent(`<html lang="fr"><body style="background: #000000">${on("#ffffff", "#000000")}${on("#ffffff", "#949494")}${on("transparent", "#ffffff")}</body></html>`);
  expect(await ruleDefects(page)).toEqual([]);
  await page.setContent(`<html lang="fr"><body style="background: #000000">${on("#ffffff", "#ffffff")}${on("#ffffff", "#969696")}${on("transparent", "#000000")}</body></html>`);
  expect(await ruleDefects(page)).toEqual([
    "status icon below 3:1: 1.00 (rgb(255, 255, 255) on #ffffff)",
    "status icon below 3:1: 2.96 (rgb(150, 150, 150) on #ffffff)",
    "status icon below 3:1: 1.00 (rgb(0, 0, 0) on #000000)",
  ]);
});

test("a status icon is measured as it ends up, not while its transition runs", async ({ page }) => {
  await page.setContent(`<html lang="fr"><body style="background: #ffffff"><style>svg { transition: color 600ms linear }</style>${icon("#000000")}</body></html>`);
  await page.locator("svg").evaluate((el) => (el.style.color = "#ffffff"));
  expect(await statusIconRatios(page)).toEqual([{ ratio: 1, detail: "rgb(255, 255, 255) on #ffffff" }]);
});
