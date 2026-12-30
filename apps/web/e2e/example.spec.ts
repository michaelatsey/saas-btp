import { expect, type Page } from "@playwright/test";

import { companyButton, openCompany, openMenu, state } from "./checks";
import { test } from "./test";

// The example company is gone (issue #618): a person sees only their own company. This file alone still names it.
const STUB = "http://127.0.0.1:4010";
const LINK = "Voir un exemple";
const ADDRESSES = ["/exemple", "/exemple/kouassi-btp", "/exemple/kouassi-btp/constats"];
const NO_SITE = "Aucun chantier pour le moment.";

const VIEWPORTS = [
  { size: "phone", viewport: { width: 390, height: 844 } },
  { size: "desktop", viewport: { width: 1280, height: 800 } },
];

async function setStub(data: { person?: string } = {}) {
  expect((await fetch(`${STUB}/__stub/state`, { method: "POST", body: JSON.stringify(data) })).status).toBe(204);
}

async function signInAs(page: Page, person: string) {
  await setStub({ person });
  await page.goto("/");
  await page.getByRole("button", { name: "Se connecter", exact: true }).click();
  await expect(state(page, "signed-in")).toBeVisible();
}

/** Neither the words nor a link to the example, in the whole document, its hidden parts included. */
async function expectNoExample(page: Page) {
  await expect(page.getByText(LINK)).toHaveCount(0);
  await expect(page.locator('a[href*="/exemple"]')).toHaveCount(0);
}

test.beforeEach(() => setStub());
test.afterEach(() => setStub());

for (const { size, viewport } of VIEWPORTS) {
  test.describe(size, () => {
    test.use({ viewport });

    test("the addresses of the example are not found, signed out and signed in", async ({ page }) => {
      const expectNotFound = async () => {
        for (const address of ADDRESSES) expect((await page.goto(address))?.status(), address).toBe(404);
      };
      await expectNotFound();
      await signInAs(page, "one");
      await expectNotFound();
    });

    test("nothing leads to the example from the first page of a company without a site, nor from the company's menu", async ({ page }) => {
      await signInAs(page, "one");
      await expect(page.getByRole("main").getByText(NO_SITE, { exact: true })).toBeVisible();
      await expectNoExample(page);
      await openMenu(page);
      await expect(companyButton(page)).toBeVisible();
      await expect((await openCompany(page)).getByRole("menuitem", { name: "Mes entreprises", exact: true })).toBeVisible();
      await expectNoExample(page);
    });

    test("nothing leads to the example from the product seen beside the founding form", async ({ page }) => {
      await signInAs(page, "none");
      await page.goto("/creer-mon-entreprise");
      await expect(page.getByLabel("Nom de l'entreprise", { exact: true })).toBeEditable();
      const seen = page.locator("[data-seen-product]");
      // On a phone too, the first page is in the document there, whether or not the screen reaches it.
      await expect(seen.getByText(NO_SITE, { exact: true })).toHaveCount(1);
      await expect(seen.locator("[data-seen-company]")).toHaveCount(1);
      await expectNoExample(page);
    });
  });
}
