import { expect, test } from "@playwright/test";

import { boundaryRatio, clippedText, focusIndicatorRatio, targetSizes, textSizes } from "./rules";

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
