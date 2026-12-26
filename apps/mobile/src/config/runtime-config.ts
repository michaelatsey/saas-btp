import Constants from "expo-constants";

// The addresses the build was configured with (app.config.ts `extra`): in a build, the config embedded
// at build time; during development, the config the development server serves
// (https://docs.expo.dev/versions/latest/sdk/constants/). A missing or invalid address is refused, its
// variable named in the log and a French message on screen (src/app/_layout.tsx).

export type RuntimeConfig = {
  apiBaseUrl: string;
  identityBaseUrl: string;
  /** Where the sign-in returns (ADR-ARCH-088); a development build without it cannot sign in. */
  signInReturnUrl?: string;
};

export class RuntimeConfigError extends Error {
  override name = "RuntimeConfigError";
}

const FIELDS = { apiBaseUrl: "API_BASE_URL", identityBaseUrl: "IDENTITY_BASE_URL", signInReturnUrl: "WEB_BASE_URL" } as const;

function address(extra: Record<string, unknown>, field: keyof typeof FIELDS): string {
  const value = extra[field];
  let url: URL | undefined;
  try {
    url = typeof value === "string" ? new URL(value) : undefined;
  } catch {
    url = undefined;
  }
  if (url && (url.username || url.password || url.search || url.hash || /[?#]/.test(value as string))) {
    throw new RuntimeConfigError(`${FIELDS[field]} (extra.${field}) must not carry a user name, a password, a query string or a fragment.`);
  }
  if (!url || (url.protocol !== "https:" && url.protocol !== "http:")) {
    throw new RuntimeConfigError(
      `${FIELDS[field]} (extra.${field}) must be an absolute http or https URL; it is ${value === undefined ? "not set" : "not"}.`,
    );
  }
  return url.href.replace(/\/+$/, "");
}

export function readRuntimeConfig(extra: Record<string, unknown> | undefined = Constants.expoConfig?.extra): RuntimeConfig {
  const values = extra ?? {};
  const addresses = { apiBaseUrl: address(values, "apiBaseUrl"), identityBaseUrl: address(values, "identityBaseUrl") };
  if (values.signInReturnUrl === undefined) return addresses;
  const signInReturnUrl = address(values, "signInReturnUrl");
  if (!signInReturnUrl.startsWith("https:")) throw new RuntimeConfigError("WEB_BASE_URL (extra.signInReturnUrl) must be an https URL.");
  return { ...addresses, signInReturnUrl };
}
