import type { Locator, Page } from "@playwright/test";
import { blend, formatHex, parse, wcagContrast } from "culori";

// The measurements of the field interface rules (design/field-interface-rules.md) on a rendered
// page. Each returns the defects it finds; an empty list means the page meets the rule.

const INTERACTIVE = 'a[href], button, input, select, textarea, summary, [role="button"], [tabindex]:not([tabindex="-1"])';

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
  const layers = (await backgroundsUnder(target)).filter((c) => alpha(c) > 0);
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
  return page.evaluate(() => {
    const h = (window as unknown as { __fieldRules: Helpers }).__fieldRules;
    const out: string[] = [];
    const width = document.documentElement.clientWidth;
    for (const el of Array.from(document.body.querySelectorAll<HTMLElement>("*"))) {
      if (!h.ownText(el) || !h.rendered(el) || h.visuallyHidden(el)) continue;
      const text = el.textContent?.trim();
      const rect = el.getBoundingClientRect();
      if (el.scrollWidth > el.clientWidth + 1 && el.clientWidth > 0) out.push(`text overflows its box: ${text}`);
      const clip = h.clippingAncestor(el)?.getBoundingClientRect();
      if (clip && (rect.right > clip.right + 0.5 || rect.left < clip.left - 0.5)) out.push(`text cut off by an ancestor: ${text}`);
      if (rect.right > width + 0.5 || rect.left < -0.5) out.push(`text outside the viewport: ${text}`);
    }
    return out;
  });
}

/** Targets under 48x48 or closer than 8px to another target. */
export async function targetSizes(page: Page): Promise<string[]> {
  await settled(page);
  await withHelpers(page);
  return page.evaluate((selector) => {
    const h = (window as unknown as { __fieldRules: Helpers }).__fieldRules;
    const targets = Array.from(document.querySelectorAll<HTMLElement>(selector))
      .filter((el) => h.rendered(el))
      .map((el) => ({ name: el.textContent?.trim() || el.getAttribute("aria-label") || el.tagName, rect: el.getBoundingClientRect() }));
    const out: string[] = [];
    for (const t of targets) {
      if (t.rect.width < 48 || t.rect.height < 48) out.push(`target under 48x48: ${t.name} (${t.rect.width}x${t.rect.height})`);
    }
    for (let i = 0; i < targets.length; i++) {
      for (let j = i + 1; j < targets.length; j++) {
        const a = targets[i].rect;
        const b = targets[j].rect;
        const dx = Math.max(0, Math.max(a.left, b.left) - Math.min(a.right, b.right));
        const dy = Math.max(0, Math.max(a.top, b.top) - Math.min(a.bottom, b.bottom));
        if (Math.hypot(dx, dy) < 8) out.push(`targets closer than 8px: ${targets[i].name} / ${targets[j].name}`);
      }
    }
    return out;
  }, INTERACTIVE);
}

/** Inputs below 16px, and any text below 14px. */
export async function textSizes(page: Page): Promise<string[]> {
  await settled(page);
  await withHelpers(page);
  return page.evaluate(() => {
    const h = (window as unknown as { __fieldRules: Helpers }).__fieldRules;
    const out: string[] = [];
    for (const el of Array.from(document.querySelectorAll<HTMLElement>("input, select, textarea"))) {
      const size = parseFloat(getComputedStyle(el).fontSize);
      if (size < 16) out.push(`input text under 16px: ${el.outerHTML.slice(0, 80)} (${size}px)`);
    }
    for (const el of Array.from(document.body.querySelectorAll<HTMLElement>("*"))) {
      if (!h.ownText(el) || !h.rendered(el) || h.visuallyHidden(el)) continue;
      const size = parseFloat(getComputedStyle(el).fontSize);
      if (size < 14) out.push(`text under 14px: ${el.textContent?.trim()} (${size}px)`);
    }
    return out;
  });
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

export function interactive(page: Page): Locator {
  return page.locator(INTERACTIVE).locator("visible=true");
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

/** A status icon's colour against the surface right behind it. */
export async function iconRatio(icon: Locator): Promise<{ ratio: number; detail: string }> {
  await settled(icon.page());
  const surface = await surfaceBehind(icon);
  const colour = await icon.evaluate((el) => getComputedStyle(el).color);
  return { ratio: contrast(compose(colour, [surface]), surface), detail: `${colour} on ${surface}` };
}
