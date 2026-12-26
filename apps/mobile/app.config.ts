// Expo's TypeScript guide: an app config that imports another TypeScript file loads tsx first
// (https://docs.expo.dev/guides/typescript/, "App config").
import "tsx/cjs";

import type { ConfigContext, ExpoConfig } from "expo/config";

import withKeptNewIntent from "./config/keep-new-intent";
import { resolveAppConfig } from "./config/resolve";
import { PRODUCT_NAME } from "./src/config/product";

// The sign-in's return, an App Link (ADR-ARCH-088). `path` is an exact match, which neither
// `pathPrefix` nor `pathPattern` is: the web application's own pages stay in the browser.
function returnFilter(address: string) {
  const { hostname, pathname } = new URL(address);
  return { action: "VIEW", autoVerify: true, data: [{ scheme: "https", host: hostname, path: pathname }], category: ["BROWSABLE", "DEFAULT"] };
}

// The field application's config (ADR-ARCH-059 decisions 1 and 2): Android only, a development
// build, one variant per environment (config/resolve.ts). No colour here: the theme comes from
// design/registry.json (src/theme/theme.ts).
export default ({ config }: ConfigContext): ExpoConfig => {
  const resolved = resolveAppConfig(process.env);
  // A return that comes while the application starts is kept by its activity.
  return withKeptNewIntent({
    ...config,
    // The variant in the launcher's name, in French (rule 7), so a staging and a development build
    // installed side by side are told apart.
    name: resolved.variant === "staging" ? `${PRODUCT_NAME} recette` : `${PRODUCT_NAME} développement`,
    // The publisher's Expo Organization owns the project in every variant: EAS CLI creates the
    // project, its signing key and its builds under it, not under the account that runs it
    // (https://docs.expo.dev/accounts/account-types/).
    owner: "atseandco",
    slug: "saas-btp-mobile",
    version: "0.0.0",
    orientation: "portrait",
    // The web platform only for the screen check (e2e/), never shipped.
    platforms: process.env.SCREEN_CHECK === "1" ? ["android", "web"] : ["android"],
    userInterfaceStyle: "automatic",
    // Expo Router (ADR-ARCH-069 decision 1), without its debugging route. No `scheme`: the router
    // starts without one, and the sign-in returns through an https App Link (ADR-ARCH-059 decision 5).
    // expo-secure-store's plugin keeps its data out of Android's backups (ADR-ARCH-059 decision 14).
    plugins: [["expo-router", { sitemap: false }], "expo-secure-store"],
    experiments: { typedRoutes: true },
    android: {
      package: resolved.androidPackage,
      ...(resolved.signInReturnUrl && { intentFilters: [returnFilter(resolved.signInReturnUrl)] }),
    },
    extra: {
      variant: resolved.variant,
      apiBaseUrl: resolved.apiBaseUrl,
      identityBaseUrl: resolved.identityBaseUrl,
      ...(resolved.signInReturnUrl && { signInReturnUrl: resolved.signInReturnUrl }),
      ...(resolved.easProjectId && { eas: { projectId: resolved.easProjectId } }),
    },
  });
};
