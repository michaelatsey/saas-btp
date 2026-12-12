// Expo's TypeScript guide: an app config that imports another TypeScript file loads tsx first
// (https://docs.expo.dev/guides/typescript/, "App config").
import "tsx/cjs";

import type { ConfigContext, ExpoConfig } from "expo/config";

import { resolveAppConfig } from "./config/resolve";
import { PRODUCT_NAME } from "./src/config/product";

// The field application's config (ADR-ARCH-059 decisions 1 and 2): Android only, a development
// build, one variant per environment (config/resolve.ts). No colour here: the theme comes from
// design/registry.json (src/theme/theme.ts).
export default ({ config }: ConfigContext): ExpoConfig => {
  const resolved = resolveAppConfig(process.env);
  return {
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
    plugins: [["expo-router", { sitemap: false }]],
    experiments: { typedRoutes: true },
    android: {
      package: resolved.androidPackage,
    },
    extra: {
      variant: resolved.variant,
      apiBaseUrl: resolved.apiBaseUrl,
      identityBaseUrl: resolved.identityBaseUrl,
      ...(resolved.easProjectId && { eas: { projectId: resolved.easProjectId } }),
    },
  };
};
