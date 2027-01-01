import { spawnSync } from "node:child_process";
import { request } from "node:http";
import { fileURLToPath } from "node:url";

import { type Browser, type BrowserContext, expect, type Page, type Request, type TestInfo } from "@playwright/test";

import { answer, ANNOTATION, type Measure, measuresOf, overCeiling, reachesPage } from "../scripts/page-weight.mjs";
import { entriesOf, MENU } from "../src/components/menu-entries";
import { FOUNDING_PATH } from "../src/lib/founding-page";
import { expectCompany, state } from "./checks";
import ceilings from "./page-weight-ceilings.json" with { type: "json" };
import { fromEdge, test } from "./test";

// What a page weighs, held under the ceilings of page-weight-ceilings.json (WEB-P9): the scripts, styles and fonts that a
// phone with an empty cache receives until the page shows its data and the network is quiet. Each is counted as the server
// sends it, compressed, without its headers; a font counts as soon as the page declares it. Neither the scripts written in
// the HTML nor what an action loads later is counted. The command scripts/measure.mjs runs the tests tagged @measure, and
// compares with the ceilings itself.
const WEB = "http://127.0.0.1:3100";
const STUB = "http://127.0.0.1:4010";
const SESSION = "__Host-Http-session";
/** The company of the stub's person "one", who has no other. */
const COMPANY = "Entreprise de test";

const KINDS = { script: "scripts", stylesheet: "styles", font: "fonts" } as const;
type Kind = keyof typeof KINDS;
/** How long nothing must be asked nor awaited before the network is called quiet. */
const QUIET_MS = 1000;
const kindOf = (sent: Request) => sent.resourceType() as Kind;

async function setStub(data: { person?: string } = {}) {
  expect((await fetch(`${STUB}/__stub/state`, { method: "POST", body: JSON.stringify(data) })).status).toBe(204);
}
test.afterEach(() => setStub());

/** Signs a person in from another browser, whose cache is not the measured one, and gives `context` their session. Returns where they arrived. */
async function signedIn(browser: Browser, context: BrowserContext, person: string) {
  await setStub({ person });
  const other = await browser.newContext({ baseURL: WEB, locale: "fr-FR", extraHTTPHeaders: fromEdge(test.info().testId) });
  const page = await other.newPage();
  await page.goto("/sign-in");
  await page.getByRole("button", { name: "Se connecter", exact: true }).click();
  await expect(state(page, "signed-in")).toBeVisible();
  const { value } = (await other.cookies()).find(({ name }) => name === SESSION)!;
  const arrival = new URL(page.url()).pathname;
  await other.close();
  await context.addCookies([{ name: SESSION, value, url: "https://127.0.0.1/", secure: true, httpOnly: true, sameSite: "Strict" }]);
  return arrival;
}

/** The scripts, styles and fonts that a page never opened before receives, with the bytes of each. */
async function received(page: Page, path: string, ready: () => Promise<void>) {
  const requests: Request[] = [];
  const failed: string[] = [];
  // Playwright's `networkidle` comes once, maybe before the data: a font that the data's words need would be missed.
  const waiting = new Set<Request>();
  let last = Date.now();
  const ended = (sent: Request) => {
    waiting.delete(sent);
    last = Date.now();
  };
  page.on("request", (sent) => {
    waiting.add(sent);
    last = Date.now();
    if (kindOf(sent) in KINDS) requests.push(sent);
  });
  page.on("requestfinished", ended);
  page.on("requestfailed", (sent) => {
    ended(sent);
    failed.push(sent.url());
  });
  await page.goto(path);
  await ready();
  // Every font the page declares, used or not in what is left on the screen: a waiting state may have one of its own, which
  // the browser asks for only when that state lasts, as on a weak network. Without this the same page has two weights.
  await page.evaluate(async () => void (await Promise.all([...document.fonts].map((font) => font.load()))));
  await expect.poll(() => waiting.size === 0 && Date.now() - last >= QUIET_MS, { message: "the network is quiet", timeout: 15_000 }).toBe(true);
  // Not the size Playwright gives, which counts how HTTP/1.1 cuts an answer into chunks.
  const sizes = await page.evaluate(() => performance.getEntriesByType("resource").map((entry) => [entry.name, (entry as PerformanceResourceTiming).encodedBodySize] as const));
  const bytesOf = new Map(sizes);
  const files = await Promise.all(requests.map(async (sent) => ({ url: sent.url(), kind: kindOf(sent), status: (await sent.response())?.status(), bytes: bytesOf.get(sent.url()) ?? 0 })));
  // A page may do without one kind of file; one that asked for none at all was not measured.
  expect(files).not.toEqual([]);
  expect(files.filter(({ url, status, bytes }) => status !== 200 || bytes === 0 || failed.includes(url))).toEqual([]);
  return files;
}

async function weigh(info: TestInfo, name: keyof typeof ceilings, page: Page, path: string, ready: () => Promise<void>) {
  const files = await received(page, path, ready);
  console.log(`${name}: ${path}, ${files.length} files`);
  for (const [kind, word] of Object.entries(KINDS)) {
    const value = files.filter((file) => file.kind === kind).reduce((sum, { bytes }) => sum + bytes, 0);
    const measure: Measure = { what: `${name}, ${word}`, value, unit: "bytes", ceiling: ceilings[name][word] };
    info.annotations.push({ type: ANNOTATION, description: JSON.stringify(measure) });
    if (!process.env.PAGE_WEIGHT_MEASURE_ONLY) {
      expect.soft(overCeiling(measure), `${measure.what}: ${value} bytes, over the ceiling of ${measure.ceiling} (e2e/page-weight-ceilings.json)`).toBe(false);
    }
  }
}

const title = (page: Page) => page.getByRole("heading", { level: 1 });
const signInReady = (page: Page) => () => expect(page.getByRole("button", { name: "Se connecter", exact: true })).toBeVisible();

test("the sign-in page weighs no more than its ceilings", { tag: "@measure" }, async ({ page }, info) => {
  await weigh(info, "sign-in page", page, "/sign-in", signInReady(page));
});

test("the first page signed in weighs no more than its ceilings", { tag: "@measure" }, async ({ page, context, browser }, info) => {
  // Where the application takes a person of one company, whatever the address: it must be the company's overview.
  const overview = entriesOf(MENU).find(({ label }) => label === "Vue d'ensemble")!;
  const arrival = await signedIn(browser, context, "one");
  await weigh(info, "first page signed in", page, arrival, async () => {
    await expect(state(page, "signed-in")).toBeVisible();
    await expect(title(page)).toHaveText(overview.label);
    await expect(page.getByRole("main").getByText("Aucun chantier pour le moment.").filter({ visible: true })).toBeVisible();
  });
  await expectCompany(page, COMPANY);
});

test("the founding page weighs no more than its ceilings", { tag: "@measure" }, async ({ page, context, browser }, info) => {
  await signedIn(browser, context, "none");
  await weigh(info, "founding page", page, FOUNDING_PATH, () => expect(page.getByLabel("Nom de l'entreprise", { exact: true })).toBeEditable());
});

test("a weight is the bytes of the compressed answer", async ({ page }) => {
  const files = await received(page, "/sign-in", signInReady(page));
  expect(new Set(files.map(({ kind }) => kind))).toEqual(new Set(Object.keys(KINDS)));
  for (const { url, kind, bytes } of files) {
    const answered = await new Promise<{ encoding?: string; bytes: number }>((resolve, reject) => {
      request(url, { headers: { "Accept-Encoding": "gzip, deflate, br, zstd" } }, (response) => {
        let length = 0;
        response.on("data", (chunk: Buffer) => (length += chunk.length));
        response.on("end", () => resolve({ encoding: response.headers["content-encoding"], bytes: length }));
      })
        .on("error", reject)
        .end();
    });
    // A font is compressed in its own format.
    expect(answered, url).toEqual({ encoding: kind === "font" ? undefined : "gzip", bytes });
  }
});

test.describe("the command", () => {
  const measure = (what: string, value = 100, ceiling = 105): Measure => ({ what, value, unit: "bytes", ceiling });
  const EXPECTED = Object.entries(ceilings).flatMap(([page, kinds]) => Object.keys(kinds).map((kind) => `${page}, ${kind}`));
  const [FIRST, SECOND, ...others] = EXPECTED;
  const OTHERS = others.map((what) => measure(what));

  test("measures a change that can reach a page, its files gone or not", () => {
    for (const path of [
      "apps/web/src/app/sign-in/page.tsx",
      "apps/web/src/components/no-longer-there.tsx",
      "apps/web/src/app/bff/founding/opening/route.ts",
      // Tailwind reads the tests too.
      "apps/web/tests/theme/no-hard-coded-colour.test.ts",
      "apps/web/e2e/page-weight-ceilings.json",
      '"apps/web/src/app/\\303\\251t\\303\\251/page.tsx"',
      "packages/api-client/src/index.ts",
      "pnpm-lock.yaml",
    ])
      expect(reachesPage(path), path).toBe(true);
    for (const path of ["", "docs/product/scope-phase-1.md", "apps/api/CLAUDE.md", "apps/mobile/package.json", "docs/apps/web/page.md"]) expect(reachesPage(path), path).toBe(false);
  });

  test("answers 0 under the ceilings and 1 above one, one line for each of the nine values", () => {
    const under = answer(0, [measure(FIRST, 105), measure(SECOND), ...OTHERS], EXPECTED);
    expect({ count: under.lines.length, first: under.lines[0], code: under.code }).toEqual({
      count: 9,
      first: 'measure: {"what":"sign-in page, scripts","value":105,"unit":"bytes","ceiling":105}',
      code: 0,
    });
    const above = answer(0, [measure(FIRST, 106), measure(SECOND), ...OTHERS], EXPECTED);
    expect({ count: above.lines.length, code: above.code }).toEqual({ count: 9, code: 1 });
  });

  test("takes nothing for a weight: a page may have no font of its own", () => {
    const none = answer(0, [measure(FIRST), measure(SECOND, 0), ...OTHERS], EXPECTED);
    expect({ line: none.lines[1], code: none.code }).toEqual({ line: 'measure: {"what":"sign-in page, styles","value":0,"unit":"bytes","ceiling":105}', code: 0 });
  });

  test("answers 2 and no line when a test or a server failed, a ceiling passed or not", () => {
    for (const value of [100, 106])
      for (const status of [1, null]) expect(answer(status, [measure(FIRST, value), measure(SECOND), ...OTHERS], EXPECTED)).toEqual({ lines: [], code: 2 });
  });

  test("answers 2 and no line when a value is missing, doubled, unknown or no size", () => {
    for (const measures of [
      [],
      [measure(FIRST, 106), ...OTHERS],
      [measure(FIRST), measure(FIRST), ...OTHERS],
      [measure(FIRST), measure(SECOND), measure(SECOND), ...OTHERS],
      [measure(FIRST), measure("another page, fonts"), ...OTHERS],
      [measure(FIRST, -1), measure(SECOND), ...OTHERS],
      [measure(FIRST, 1.5), measure(SECOND), ...OTHERS],
      [measure(FIRST, 100, NaN), measure(SECOND), ...OTHERS],
    ])
      expect(answer(0, measures, EXPECTED), JSON.stringify(measures)).toEqual({ lines: [], code: 2 });
  });

  test("names its values without an address nor a character its reader refuses", () => {
    for (const page of Object.keys(ceilings)) expect(page).toMatch(/^[a-z -]+$/);
  });

  test("reads the measures of a report, however deep", () => {
    const annotations = [{ type: "issue", description: "not JSON" }, { type: ANNOTATION, description: JSON.stringify(measure(FIRST)) }];
    expect(measuresOf({ suites: [{ specs: [], suites: [{ specs: [{ tests: [{ annotations }] }] }] }] })).toEqual([measure(FIRST)]);
  });

  const run = (input: string) => {
    const { stdout, status } = spawnSync(process.execPath, [fileURLToPath(new URL("../scripts/measure.mjs", import.meta.url))], { input, encoding: "utf8" });
    return { stdout, status };
  };

  test("says that no page is concerned, without a build", () => {
    expect(run("docs/product/scope-phase-1.md\napps/api/CLAUDE.md\n")).toEqual({ stdout: "measure: no-page\n", status: 0 });
  });

  test("fails without a path: what lists the change may have failed", () => {
    for (const nothing of ["", "\n"]) expect(run(nothing)).toEqual({ stdout: "", status: 2 });
  });
});
