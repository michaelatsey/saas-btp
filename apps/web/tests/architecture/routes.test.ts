import { readdirSync } from "node:fs";
import { relative } from "node:path";
import { fileURLToPath } from "node:url";

import { expect, it } from "vitest";

import nextConfig from "../../next.config";
import { entriesOf, MENU } from "../../src/components/menu-entries";
import { FOUNDING_PATH } from "../../src/lib/founding-page";

// The closed list of the pages' addresses (ADR-ARCH-098 section 5). A new page is added there first, then here.
const C = "/companies/[companyId]";
const PAGES = [
  "/",
  "/inbox",
  "/tasks",
  C,
  `${C}/sites`,
  `${C}/site-follow-up/journal`,
  `${C}/documents`,
  `${C}/dashboards`,
  `${C}/reports`,
  `${C}/safety/constats`,
  `${C}/safety/audits`,
  `${C}/safety/briefings`,
  `${C}/corrective-actions`,
  `${C}/settings/information`,
  `${C}/settings/members`,
  `${C}/settings/roles`,
  `${C}/settings/subscription`,
  "/account/profile",
  "/account/security",
  "/account/devices",
  "/account/preferences",
  "/account/notifications",
  "/account/companies",
  "/companies/new",
];
// In the decision's list too, and not built: BP-006's issues move them above.
const NOT_BUILT = [`${C}/sites/new`, `${C}/sites/[siteId]`];
const SIGN_IN = ["/sign-in", "/sign-in/complete"];
const TECHNICAL = [
  "/.well-known/assetlinks.json",
  "/bff/[target]/[...path]",
  "/bff/founding",
  "/bff/founding/[reference]",
  "/bff/founding/author",
  "/bff/founding/opening",
  "/bff/sign-in",
  "/bff/sign-in/callback",
  "/bff/sign-in/complete",
  "/bff/sign-out",
  "/health/ready",
];

const APP = fileURLToPath(new URL("../../src/app", import.meta.url));
/** The addresses that have a file of this kind, whatever its extension; the folders in brackets are in no address. */
const routes = (kind: "page" | "route") =>
  readdirSync(APP, { recursive: true, withFileTypes: true })
    .filter(({ name }) => new RegExp(`^${kind}\\.[a-z]+$`).test(name))
    .map(({ parentPath }) => `/${relative(APP, parentPath).split("/").filter((segment) => !/^\(.*\)$/.test(segment)).join("/")}`)
    .sort();

/**
 * Next.js's files that give no address, and the stylesheet. Any other one may: `sitemap.ts`, `robots.txt`, `manifest.ts`, an icon
 * or a share image is served at an address of its own.
 */
const WITHOUT_ADDRESS = /^((layout|template|loading|error|global-error|not-found|default)\.tsx|globals\.css)$/;
const withAnotherAddress = (names: string[]) => names.filter((name) => !/^(page|route)\.[a-z]+$/.test(name) && !WITHOUT_ADDRESS.test(name));

it("has no file that Next.js serves at an address in neither list, such as those of its metadata", () => {
  const files = readdirSync(APP, { recursive: true, withFileTypes: true }).filter((entry) => entry.isFile());
  expect(files.length).toBeGreaterThan(PAGES.length);
  expect(withAnotherAddress(files.map(({ name }) => name))).toEqual([]);
  const SERVED = ["sitemap.ts", "sitemap.xml", "robots.ts", "manifest.webmanifest", "favicon.ico", "icon.tsx", "icon1.png", "apple-icon.png", "opengraph-image.tsx", "twitter-image.jpg"];
  expect(withAnotherAddress(["layout.tsx", ...SERVED, "page.tsx"])).toEqual(SERVED);
});

it("has the pages of the closed list, and no other", () => {
  expect(routes("page")).toEqual([...PAGES, ...SIGN_IN].sort());
  for (const path of NOT_BUILT) expect(PAGES).not.toContain(path);
});

it("has the technical addresses, and no other", () => {
  expect(routes("route")).toEqual(TECHNICAL);
});

it("writes each address in English words of lower case, with no name in it", () => {
  for (const path of PAGES) expect(path.replace(C, ""), path).toMatch(/^(\/[a-z]+(-[a-z]+)*)*\/?$/);
});

it("takes the menu's addresses and the founding page's from that list", () => {
  expect([...entriesOf(MENU).map(({ path }) => path), "/", FOUNDING_PATH].sort()).toEqual([...PAGES].sort());
});

it("leads the four entrances without a page to one, for now, and no former address anywhere", async () => {
  expect(await nextConfig.redirects!()).toEqual([
    { source: "/companies", destination: "/account/companies", permanent: false },
    { source: "/account", destination: "/account/profile", permanent: false },
    { source: "/companies/:companyId/safety", destination: "/companies/:companyId/safety/constats", permanent: false },
    { source: "/companies/:companyId/settings", destination: "/companies/:companyId/settings/information", permanent: false },
  ]);
  expect([nextConfig.rewrites, nextConfig.basePath, nextConfig.i18n]).toEqual([undefined, undefined, undefined]);
});
