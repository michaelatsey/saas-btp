import type { Locator, Page } from "@playwright/test";
import { blend, formatHex, parse, wcagContrast } from "culori";

// The measurements of the field interface rules (design/field-interface-rules.md) on a rendered
// page. Each returns the defects it finds; an empty list means the page meets the rule.

const CONTROLS = 'a[href], button, input, select, textarea, summary, [role="button"], [role="menuitem"], [role="menuitemradio"], [role="option"], [tabindex]:not([tabindex="-1"])';
/** What Base UI lays over the page while a modal menu is open: a press anywhere behind it, on the menu's trigger too, does one thing, closing it. */
const BACKDROP = '[role="presentation"][data-base-ui-inert]:not([inert])';
/** An open popover that has laid that backdrop itself, right before the element that places it: not one over a modal dialog, whose backdrop is the dialog's. */
const MODAL_POPOVER = `${BACKDROP} + * > [data-slot="popover-content"][data-open]`;
/** What a person can act on now: every control, or those of an open modal dialog, menu or popover, whichever is the last one opened. */
const INTERACTIVE = `body:not(:has(${BACKDROP})) :is(${CONTROLS}), body:not(:has([role="menu"][data-open])):not(:has(${MODAL_POPOVER})) [role="dialog"] :is(${CONTROLS}), [role="menu"] :is(${CONTROLS}), ${MODAL_POPOVER} :is(${CONTROLS})`;

/** A colour as its hex value, composed over the layers under it (bottom first). */
export function compose(colour: string, under: string[] = []): string {
  const [first, ...rest] = [...under, colour].map((c) => {
    const parsed = parse(c);
    if (!parsed) throw new Error(`not a colour: ${c}`);
    return parsed;
  });
  return formatHex(blend([first, ...rest], "normal"))!;
}

export function contrast(a: string, b: string): number {
  return wcagContrast(a, b);
}

export function alpha(colour: string): number {
  return parse(colour)?.alpha ?? 1;
}

/** The background colours under an element, from <html> down to its parent (computed values). */
async function backgroundsUnder(target: Locator): Promise<string[]> {
  return target.evaluate((el) => {
    const chain: string[] = [];
    for (let node = el.parentElement; node; node = node.parentElement) {
      chain.unshift(getComputedStyle(node).backgroundColor);
    }
    return chain;
  });
}

/** The opaque surface an element is drawn on. */
export async function surfaceBehind(target: Locator): Promise<string> {
  return surfaceOf(await backgroundsUnder(target));
}

/** The opaque surface that backgrounds make, one over the other (bottom first). */
function surfaceOf(backgrounds: string[]): string {
  const layers = backgrounds.filter((c) => alpha(c) > 0);
  // The canvas under everything is white when nothing paints it.
  return compose(layers.length ? layers[layers.length - 1] : "#ffffff", ["#ffffff", ...layers.slice(0, -1)]);
}

/**
 * Helpers run in the page, defined once per document: what is rendered (fixed-position elements
 * included, unlike `offsetParent`), what is hidden for screen readers on purpose (`sr-only`), and the
 * nearest ancestor that clips.
 */
async function withHelpers(page: Page): Promise<void> {
  await page.evaluate(() => {
    const w = window as unknown as { __fieldRules?: unknown };
    if (w.__fieldRules) return;
    const rendered = (el: Element) => el.checkVisibility({ visibilityProperty: true, opacityProperty: false });
    const visuallyHidden = (el: Element) => {
      for (let node: Element | null = el; node; node = node.parentElement) {
        const s = getComputedStyle(node);
        const r = node.getBoundingClientRect();
        if (s.clip !== "auto" && s.clip !== "") return true;
        if (s.clipPath !== "none") return true;
        if (r.width <= 1 && r.height <= 1 && s.overflow !== "visible") return true;
      }
      return false;
    };
    const clippingAncestor = (el: Element) => {
      for (let node = el.parentElement; node && node !== document.body; node = node.parentElement) {
        if (getComputedStyle(node).overflowX !== "visible") return node;
      }
      return null;
    };
    const ownText = (el: Element) =>
      Array.from(el.childNodes).some((n) => n.nodeType === Node.TEXT_NODE && n.textContent?.trim());
    w.__fieldRules = { rendered, visuallyHidden, clippingAncestor, ownText };
  });
}

type Helpers = {
  rendered: (el: Element) => boolean;
  visuallyHidden: (el: Element) => boolean;
  clippingAncestor: (el: Element) => Element | null;
  ownText: (el: Element) => boolean;
};

export async function horizontalOverflow(page: Page): Promise<string[]> {
  await settled(page);
  const { scrollWidth, clientWidth } = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth,
    clientWidth: document.documentElement.clientWidth,
  }));
  return scrollWidth > clientWidth ? [`page scrolls horizontally: ${scrollWidth} > ${clientWidth}`] : [];
}

/**
 * Elements whose own text overflows their box, is cut off by an ancestor that clips, or leaves the
 * viewport. Text hidden for screen readers on purpose is not a label on screen.
 */
export async function clippedText(page: Page): Promise<string[]> {
  await settled(page);
  await withHelpers(page);
  return page.evaluate(([folded, shortened]) => {
    const h = (window as unknown as { __fieldRules: Helpers }).__fieldRules;
    const out: string[] = [];
    const width = document.documentElement.clientWidth;
    for (const el of Array.from(document.body.querySelectorAll<HTMLElement>("*"))) {
      if (!h.ownText(el) || !h.rendered(el) || h.visuallyHidden(el)) continue;
      const text = el.textContent?.trim();
      const rect = el.getBoundingClientRect();
      if (el.matches(shortened) && getComputedStyle(el).textOverflow === "ellipsis") continue;
      if (el.closest(folded)) {
        const edge = h.clippingAncestor(el)?.getBoundingClientRect();
        if (getComputedStyle(el).opacity === "0" || (edge && rect.left >= edge.right - 0.5)) continue;
      }
      if (el.scrollWidth > el.clientWidth + 1 && el.clientWidth > 0) out.push(`text overflows its box: ${text}`);
      const clip = h.clippingAncestor(el)?.getBoundingClientRect();
      if (clip && (rect.right > clip.right + 0.5 || rect.left < clip.left - 0.5)) out.push(`text cut off by an ancestor: ${text}`);
      if (rect.right > width + 0.5 || rect.left < -0.5) out.push(`text outside the viewport: ${text}`);
    }
    return out;
  }, [FOLDED, SHORTENED]);
}

/**
 * The layout of the pages after signing in, which follows shadcn/ui's sizes and WCAG 2.2 AA (ADR-ARCH-093). Every
 * other page keeps the field interface rules.
 */
export const PRODUCT = 'main[data-slot="sidebar-inset"]:not([role])';

/**
 * The edge of the side menu, 16px wide, which folds it as the button of the site header does: WCAG 2.2 SC 2.5.8 leaves out a
 * target whose function another one of the page has. It takes the mouse only, out of the keyboard's order.
 */
const RAIL = '[data-slot="sidebar-rail"]';
const TRIGGER = '[data-slot="sidebar-trigger"]';

/** The side menu folded to its icons, which cuts nothing: what it does not show is wholly outside its buttons, or unseen. */
const FOLDED = '[data-slot="sidebar"][data-collapsible="icon"]';

/** The company's names in the side menu, one line each, ended by an ellipsis when they are long: « Mes entreprises » has them whole. */
const SHORTENED = "[data-side-menu] [data-menu-company] *";

/** Where a finger is expected: a screen under 64rem wide, or a coarse pointer (rule 1). */
const TOUCH = "(width < 64rem), (pointer: coarse)";

/**
 * What answers the finger, not the box drawn (rule 1): from a control's centre, how far up, down, left and
 * right a point still gives the control, or the label that gives it the focus. Where a finger is expected
 * (TOUCH) that area is at least 48x48 and 8px away from any other; with a fine pointer it is at least
 * 24x24 (WCAG 2.2 SC 2.5.8), as on every page after signing in (PRODUCT). Every rendered control is measured, brought on the screen if it is not there:
 * one that answers nowhere is a defect. Two are left out, which take no press of their own: a control of an `inert`
 * part, and the page behind a modal menu, measured without it (INTERACTIVE). One that is `disabled` is measured by
 * its box, since the browser gives no point to some of them. Of a control in a part that
 * scrolls, what counts near a control outside it is every place that scrolling can give it, within that part.
 */
export async function targetSizes(page: Page): Promise<string[]> {
  await settled(page);
  await withHelpers(page);
  return page.evaluate(
    ({ selector, touch, product, rail, trigger }) => {
      const h = (window as unknown as { __fieldRules: Helpers }).__fieldRules;
      const [least, apart] = matchMedia(touch).matches && !document.querySelector(product) ? [48, 8] : [24, 0];
      // The browser places a box to 1/64 of a pixel, and answers at a point as finely.
      const STEP = 1 / 64;
      const placed = (edge: number) => Math.round(edge / STEP) * STEP;
      const FAR = 2000;
      const answers = (el: HTMLElement, x: number, y: number) => {
        const hit = document.elementFromPoint(x, y);
        if (!hit) return false;
        if (el.contains(hit)) return true;
        // Between the control and what is hit, another control takes the press.
        if (hit.closest(selector)) return false;
        return hit.closest("label")?.control === el;
      };
      /** How far from its centre `el` answers in one direction, without a break: by whole pixels, then to the step. */
      const reach = (el: HTMLElement, x: number, y: number, dx: number, dy: number) => {
        let far = 0;
        while (far < FAR && answers(el, x + dx * (far + 1), y + dy * (far + 1))) far += 1;
        for (let part = 0.5; part >= STEP; part /= 2) if (answers(el, x + dx * (far + part), y + dy * (far + part))) far += part;
        return far;
      };

      const out: string[] = [];
      const targets = Array.from(document.querySelectorAll<HTMLElement>(selector))
        .filter((el) => h.rendered(el) && !el.closest("[inert]"))
        .map((el) => ({ el, name: el.textContent?.trim() || el.getAttribute("aria-label") || el.id || el.tagName, box: el.getBoundingClientRect() }));
      // Every area in the coordinates of one scroll position, whatever was scrolled to measure it.
      const scrolled = new Map<Element, [number, number]>();
      for (const { el } of targets) {
        for (let node: Element | null = el; node; node = node.parentElement) scrolled.set(node, [node.scrollLeft, node.scrollTop]);
      }
      const areas = targets.map(({ el, name, box }) => {
        if (el.matches(":disabled")) return { el, name, left: box.left, right: box.right, top: box.top, bottom: box.bottom };
        el.scrollIntoView({ block: "center", inline: "center", behavior: "instant" });
        const now = el.getBoundingClientRect();
        const [x, y] = [Math.floor(now.left + now.width / 2), Math.floor(now.top + now.height / 2)];
        if (!answers(el, x, y)) {
          out.push(`target that does not answer: ${name}`);
          return undefined;
        }
        const [left, right, top, bottom] = [reach(el, x, y, -1, 0), reach(el, x, y, 1, 0), reach(el, x, y, 0, -1), reach(el, x, y, 0, 1)];
        // A point stands for the pixel that begins there: the last one that answers is a step short of the right or
        // bottom edge, and a pixel less a step before the left or top one.
        const [dx, dy] = [box.left - now.left, box.top - now.top];
        return {
          el,
          name,
          left: placed(x - left + 1 - STEP + dx),
          right: placed(x + right + STEP + dx),
          top: placed(y - top + 1 - STEP + dy),
          bottom: placed(y + bottom + STEP + dy),
        };
      });
      for (const [node, [left, top]] of scrolled) node.scrollTo({ left, top, behavior: "instant" });

      const measured = areas.filter((area) => area !== undefined);
      for (const { el, name, left, right, top, bottom } of measured) {
        const [width, height] = [right - left, bottom - top];
        if (el.matches(rail) && document.querySelector(product)?.querySelector(trigger)) continue;
        if (width < least || height < least) {
          out.push(`target under ${least}x${least}: ${name} (${width.toFixed(2)}x${height.toFixed(2)})`);
        }
      }
      type Area = (typeof measured)[number];
      /** Where `one` can answer while `other` stays: moved as far as each part that holds it alone scrolls, and cut by it. */
      const reached = (one: Area, other: Area) => {
        const seen = { left: one.left, right: one.right, top: one.top, bottom: one.bottom };
        for (let node = one.el.parentElement; node && node !== document.body && !node.contains(other.el); node = node.parentElement) {
          if (!/auto|scroll/.test(getComputedStyle(node).overflowY)) continue;
          const clip = node.getBoundingClientRect();
          seen.left = Math.max(seen.left - (node.scrollWidth - node.clientWidth - node.scrollLeft), clip.left);
          seen.right = Math.min(seen.right + node.scrollLeft, clip.right);
          seen.top = Math.max(seen.top - (node.scrollHeight - node.clientHeight - node.scrollTop), clip.top);
          seen.bottom = Math.min(seen.bottom + node.scrollTop, clip.bottom);
        }
        return seen.left < seen.right && seen.top < seen.bottom ? seen : undefined;
      };
      for (const [i, first] of measured.entries()) {
        for (const second of measured.slice(i + 1)) {
          const [a, b] = [reached(first, second), reached(second, first)];
          if (!a || !b) continue;
          const dx = Math.max(0, Math.max(a.left, b.left) - Math.min(a.right, b.right));
          const dy = Math.max(0, Math.max(a.top, b.top) - Math.min(a.bottom, b.bottom));
          if (Math.hypot(dx, dy) < apart) out.push(`targets closer than ${apart}px: ${first.name} / ${second.name}`);
        }
      }
      return out;
    },
    { selector: INTERACTIVE, touch: TOUCH, product: PRODUCT, rail: RAIL, trigger: TRIGGER },
  );
}

/** A field's text below 16px on a screen under 64rem wide, where a phone's browser zooms on it; any text below 14px, but on a page after signing in, whose labels are shadcn/ui's (rule 4). */
export async function textSizes(page: Page): Promise<string[]> {
  await settled(page);
  await withHelpers(page);
  return page.evaluate((product) => {
    const h = (window as unknown as { __fieldRules: Helpers }).__fieldRules;
    const out: string[] = [];
    const least = matchMedia("(width < 64rem)").matches ? 16 : 14;
    for (const el of Array.from(document.querySelectorAll<HTMLElement>("input:not([type=hidden]), select, textarea"))) {
      const size = parseFloat(getComputedStyle(el).fontSize);
      if (size < least) out.push(`input text under ${least}px: ${el.outerHTML.slice(0, 80)} (${size}px)`);
    }
    if (document.querySelector(product)) return out;
    for (const el of Array.from(document.body.querySelectorAll<HTMLElement>("*"))) {
      if (!h.ownText(el) || !h.rendered(el) || h.visuallyHidden(el)) continue;
      const size = parseFloat(getComputedStyle(el).fontSize);
      if (size < 14) out.push(`text under 14px: ${el.textContent?.trim()} (${size}px)`);
    }
    return out;
  }, PRODUCT);
}

/** Lines of more than 75 characters, as the browser broke them (rule 8). */
export async function lineLengths(page: Page): Promise<string[]> {
  await settled(page);
  await withHelpers(page);
  return page.evaluate((shortened) => {
    const h = (window as unknown as { __fieldRules: Helpers }).__fieldRules;
    const out: string[] = [];
    const longest = (text: string) => {
      const line = text.replace(/\s+/g, " ").trim();
      if (line.length > 75) out.push(`line over 75 characters: ${line} (${line.length})`);
    };
    // A line goes on through what is inline in its block: a word in bold does not begin another.
    const blockOf = (el: Element) => {
      let block = el;
      while (block.parentElement && getComputedStyle(block).display === "inline") block = block.parentElement;
      return block;
    };
    const range = document.createRange();
    const texts = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    let [line, bottom, block]: [string, number, Element | undefined] = ["", -Infinity, undefined];
    while (texts.nextNode()) {
      const node = texts.currentNode;
      const el = node.parentElement!;
      const text = node.textContent ?? "";
      if (!text.trim() || !h.rendered(el) || h.visuallyHidden(el)) continue;
      if (el.matches(shortened) && getComputedStyle(el).textOverflow === "ellipsis") continue;
      const own = blockOf(el);
      for (let i = 0; i < text.length; i++) {
        range.setStart(node, i);
        range.setEnd(node, i + 1);
        const rect = range.getBoundingClientRect();
        // A character starts a line when it is drawn wholly under the one before, or in another block.
        if (own !== block || (rect.height && rect.top >= bottom - 1)) {
          longest(line);
          [line, bottom, block] = ["", -Infinity, own];
        }
        if (rect.height) bottom = rect.bottom;
        line += text[i];
      }
    }
    longest(line);
    return out;
  }, SHORTENED);
}

/**
 * Waits until every finite transition and animation of the page has finished, so what is measured is
 * what stays on screen, however fast the machine is. A style change (a hover, a focus, a stylesheet
 * added) starts a transition: a colour read while it runs is a colour on its way. Endless animations
 * (a spinning icon) are not waited for; they move, they do not change colour. Every measurement below
 * calls it first.
 */
export async function settled(page: Page): Promise<void> {
  await page.evaluate(async () => {
    // getAnimations() flushes styles, so a transition a change has just started is in the list.
    for (let round = 0; round < 20; round++) {
      const finite = document.getAnimations().filter((a) => {
        const end = a.effect?.getComputedTiming().endTime;
        return a.playState !== "finished" && typeof end === "number" && Number.isFinite(end);
      });
      if (!finite.length) return;
      await Promise.all(finite.map((a) => a.finished.catch(() => undefined)));
    }
    throw new Error("the page's transitions did not settle");
  });
}

/** What a person can act on now, by the keyboard too. */
export function interactive(page: Page): Locator {
  return page.locator(INTERACTIVE).and(page.locator(`:not(${RAIL})`)).locator("visible=true");
}

/**
 * A control's boundary as rendered: its border where one is drawn, otherwise its own background
 * where that forms its edge, against the surface next to it. The better of the two is what a
 * person sees as the edge.
 */
export async function boundaryRatio(control: Locator): Promise<{ ratio: number; detail: string }> {
  await settled(control.page());
  const surface = await surfaceBehind(control);
  const style = await control.evaluate((el) => {
    const s = getComputedStyle(el);
    return { border: s.borderTopColor, borderWidth: parseFloat(s.borderTopWidth), fill: s.backgroundColor };
  });
  const fill = compose(style.fill, [surface]);
  const candidates: Array<[string, number]> = [[`fill ${style.fill}`, contrast(fill, surface)]];
  if (style.borderWidth > 0) {
    candidates.push([`border ${style.border}`, contrast(compose(style.border, [surface, fill]), surface)]);
  }
  const [detail, ratio] = candidates.reduce((best, c) => (c[1] > best[1] ? c : best));
  return { ratio, detail: `${detail} on ${surface}` };
}

/** What may be drawn without an edge: a menu's items, and the entries of the side menu (`ui/sidebar.tsx`), told by their words. */
const EDGELESS = '[role="menuitem"], [role="menuitemradio"], [data-slot="sidebar-menu-button"]';

/**
 * Whether a control is one of them, and is drawn as one: no border, and no fill but the theme's surface behind
 * a hovered or current entry. With any border, or any other fill, its edge is measured like every control's.
 */
export async function drawnWithoutEdge(control: Locator): Promise<boolean> {
  await settled(control.page());
  return control.evaluate((el, kinds) => {
    if (!el.matches(kinds)) return false;
    const transparent = (colour: string) => /^(transparent|rgba\(0, 0, 0, 0\))$/.test(colour);
    const s = getComputedStyle(el);
    for (const side of ["Top", "Right", "Bottom", "Left"] as const) {
      if (parseFloat(s[`border${side}Width`]) > 0 && !transparent(s[`border${side}Color`])) return false;
    }
    if (transparent(s.backgroundColor)) return true;
    const probe = document.body.appendChild(document.createElement("div"));
    const surfaces = ["--accent", "--sidebar-accent"].map((name) => {
      probe.style.backgroundColor = `var(${name})`;
      return getComputedStyle(probe).backgroundColor;
    });
    probe.remove();
    return surfaces.includes(s.backgroundColor);
  }, EDGELESS);
}

/** The focus indicator as drawn (the ring's box-shadow, or the outline) against the surface. */
export async function focusIndicatorRatio(control: Locator): Promise<{ ratio: number; detail: string }> {
  await settled(control.page());
  const surface = await surfaceBehind(control);
  const drawn = await control.evaluate((el) => {
    const s = getComputedStyle(el);
    return { shadow: s.boxShadow, outline: s.outlineStyle !== "none" && parseFloat(s.outlineWidth) > 0 ? s.outlineColor : null };
  });
  const colours: string[] = [];
  if (drawn.outline) colours.push(drawn.outline);
  // Each box-shadow layer: "<colour> <x> <y> <blur> <spread>"; a ring is a layer with a spread.
  for (const layer of drawn.shadow === "none" ? [] : drawn.shadow.split(/,(?![^(]*\))/)) {
    const colour = layer.match(/(?:rgba?|oklch|oklab|lab|lch|hsla?|color)\([^)]*\)|#[0-9a-f]{3,8}/i)?.[0];
    const lengths = layer.replace(colour ?? "", "").trim().split(/\s+/).map(parseFloat);
    if (colour && alpha(colour) > 0 && (lengths[3] ?? 0) > 0) colours.push(colour);
  }
  if (!colours.length) return { ratio: 0, detail: `no focus indicator drawn (box-shadow ${drawn.shadow})` };
  const ratios = colours.map((c) => contrast(compose(c, [surface]), surface));
  const ratio = Math.max(...ratios);
  return { ratio, detail: `${colours.join(" | ")} on ${surface}` };
}

/**
 * How an item of the account's menu shows the focus on the pages after signing in: as shadcn/ui draws it, by the theme's
 * `accent` behind it and no ring (ADR-ARCH-093). What is wrong with it, the text's contrast on that surface included.
 */
export async function itemFocusDefects(item: Locator): Promise<string[]> {
  await settled(item.page());
  const surface = await surfaceBehind(item);
  const drawn = await item.evaluate((el) => {
    const probe = document.body.appendChild(document.createElement("div"));
    probe.style.backgroundColor = "var(--accent)";
    const accent = getComputedStyle(probe).backgroundColor;
    probe.remove();
    const { backgroundColor, color } = getComputedStyle(el);
    return { name: el.textContent?.trim(), focused: el === document.activeElement, accent, backgroundColor, color };
  });
  const out: string[] = [];
  if (!drawn.focused) out.push(`not focused: ${drawn.name}`);
  if (drawn.backgroundColor !== drawn.accent) out.push(`the focus is not drawn by accent: ${drawn.name} (${drawn.backgroundColor})`);
  const fill = compose(drawn.backgroundColor, [surface]);
  if (fill === surface) out.push(`the focus has the colour of the menu: ${drawn.name} (${surface})`);
  const ratio = contrast(compose(drawn.color, [fill]), fill);
  if (ratio < 4.5) out.push(`text under 4.5:1 on the focus: ${drawn.name} (${ratio.toFixed(2)})`);
  return out;
}

/** An icon's colour against the surface right behind it, from the backgrounds under the icon. */
function ratioOn(colour: string, backgrounds: string[]): { ratio: number; detail: string } {
  const surface = surfaceOf(backgrounds);
  return { ratio: contrast(compose(colour, [surface]), surface), detail: `${colour} on ${surface}` };
}

/** One icon's colour against the surface right behind it, on a page that does not change meanwhile (`frozen`). */
export async function iconRatio(icon: Locator): Promise<{ ratio: number; detail: string }> {
  await settled(icon.page());
  const backgrounds = await backgroundsUnder(icon);
  return ratioOn(await icon.evaluate((el) => getComputedStyle(el).color), backgrounds);
}

/**
 * The same for every status icon of the page, found and read in one task of the page: React keeps a former message
 * beside the new one for an instant, so an icon may be gone by the next call.
 */
export async function statusIconRatios(page: Page): Promise<Array<{ ratio: number; detail: string }>> {
  await settled(page);
  const icons = await page.evaluate(() =>
    Array.from(document.querySelectorAll("[data-status-icon]"), (el) => {
      const backgrounds: string[] = [];
      for (let node = el.parentElement; node; node = node.parentElement) backgrounds.unshift(getComputedStyle(node).backgroundColor);
      return { colour: getComputedStyle(el).color, backgrounds };
    }),
  );
  return icons.map(({ colour, backgrounds }) => ratioOn(colour, backgrounds));
}
