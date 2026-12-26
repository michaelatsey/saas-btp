import { expect, test } from "@playwright/test";

// The statement Android reads to verify the field application's App Link (ADR-ARCH-088), from the built
// server: a direct 200, in JSON (https://developer.android.com/training/app-links/verify-applinks).
test("the web application names the field application of staging, and no other", async ({ request }) => {
  const response = await request.get("/.well-known/assetlinks.json", { maxRedirects: 0 });
  expect(response.status()).toBe(200);
  expect(response.headers()["content-type"]).toBe("application/json");
  expect(await response.json()).toEqual([
    {
      relation: ["delegate_permission/common.handle_all_urls"],
      target: {
        namespace: "android_app",
        package_name: "com.atseandco.rocelis.staging",
        sha256_cert_fingerprints: ["63:37:EC:90:CB:D8:61:95:C6:B4:62:71:B9:A2:95:DD:3D:3E:9C:39:48:BC:B1:3A:32:20:28:FE:92:67:43:DB"],
      },
    },
  ]);
});
