import { expect, test } from "@playwright/test";

// No search engine indexes the application (ADR-ARCH-087): the built server says so on every answer, pages,
// Route Handlers, refusals and unknown paths alike.
for (const path of ["/", "/sign-in/complete", "/health/ready", "/bff/identity/me/means", "/no-such-page"]) {
  test(`${path} is not to be indexed`, async ({ request }) => {
    const response = await request.get(path);
    expect(response.headers()["x-robots-tag"]).toBe("noindex");
  });
}

test("no robots.txt keeps a crawler from reading that header", async ({ request }) => {
  expect((await request.get("/robots.txt")).status()).toBe(404);
});
