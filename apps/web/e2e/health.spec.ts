import { expect, test } from "@playwright/test";

// The readiness route in the built application (`next start`), which the image's health check
// requests (ADR-ARCH-068): answered at request time, without the API or the identity host.
test("the built server is ready while its session store can be used", async ({ request }) => {
  const response = await request.get("/health/ready");
  expect(response.status()).toBe(200);
  expect(response.headers()["cache-control"]).toBe("no-store");
  expect(await response.text()).toBe("");
});
