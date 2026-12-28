import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

import type { Page } from "@playwright/test";

// The identity host's pages (ADR-ARCH-091), which no .NET test opens in a browser: the files of
// ./identity-pages/ are what the host serves, written and held to it by its own suite
// (IdentityPagesFixtureTests), and the fonts those it embeds. They are served here at an origin of their
// own, each with the Content-Security-Policy the host gives it.
const FOLDER = new URL("./identity-pages/", import.meta.url);
const FONTS = new URL("../../api/src/modules/Identity/SaasBtp.Identity.Features/PageAssets/Fonts/", import.meta.url);
const file = (name: string) => readFileSync(fileURLToPath(new URL(name, FOLDER)), "utf8");
export const PAGES = JSON.parse(file("pages.json")) as Array<{ name: string; path: string; contentSecurityPolicy: string }>;

export const ORIGIN = "https://identity.example.test";
export const WIDGET = "https://challenges.cloudflare.com/turnstile/v0/api.js";
// In place of Cloudflare's widget: an empty box of its size. The real one is looked at on staging.
const WIDGET_STAND_IN = `for (const place of document.querySelectorAll(".cf-turnstile")) {
  const box = place.appendChild(document.createElement("div"));
  box.style.width = "300px";
  box.style.height = "65px";
}`;

export type Answer = { outcome: string; heading: string | null; text: string; acceptsFactorCode: boolean };

/**
 * Serves the page `name` as the host does; `post` answers the stop page's posts, null for a failure with no body; without
 * `fonts`, their files never come.
 */
export async function openIdentityPage(page: Page, name: string, post: (path: string) => Promise<Answer | null> | Answer | null = () => null, { fonts = true } = {}) {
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
    if (url.pathname.startsWith("/fonts/"))
      return fonts ? route.fulfill({ contentType: "font/woff2", body: readFileSync(fileURLToPath(new URL(url.pathname.slice("/fonts/".length), FONTS))) }) : route.abort();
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
