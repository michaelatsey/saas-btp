// The variant and the addresses of a build, resolved from the environment Expo CLI evaluates
// app.config.ts in (#313). A pure function, so the rules are tested (tests/resolve-config.test.ts)
// and app.config.ts only passes it `process.env`.
//
// - development: the variant when APP_VARIANT is unset. A missing address takes the local API's
//   default below, so every command resolves it the same way whatever its mode and whatever
//   loads the config: `expo start` and `expo config` (development mode), `expo export` and an EAS
//   build of the development profile (production mode, no dotenv file loaded). Override them from
//   the shell or a `.env.development.local` of your own machine (git ignores it).
// - staging: no default. A missing address, an address that is not https:// (a release build on
//   Android 9 and later refuses cleartext by default) or a missing EAS project ID throws, so no
//   staging build is produced without them.
// - WEB_BASE_URL, the web application's origin, gives the address the sign-in returns to, an https
//   App Link (ADR-ARCH-088). Staging requires it. A development build without it has no App Link and
//   cannot sign in; with it, the identity host must be https too.
// - any variant: an address that carries a user name, a password, a query string or a fragment
//   throws, and no address error echoes the value: `extra` is public, embedded in the application's
//   bundle, so an address is a scheme, a host, a port and a path, nothing that could hold a credential.

export type AppVariant = "development" | "staging";

export type ResolvedAppConfig = {
  variant: AppVariant;
  androidPackage: string;
  apiBaseUrl: string;
  identityBaseUrl: string;
  /** Where the sign-in returns; absent from a development build without WEB_BASE_URL. */
  signInReturnUrl?: string;
  easProjectId?: string;
};

/** The base application ID: the publisher's domain reversed. Provisional until the first Google Play upload. */
export const BASE_APPLICATION_ID = "com.atseandco.rocelis";

/** The local API's and identity host's addresses, as apps/web/.env.example uses them. Not secrets. */
export const DEVELOPMENT_DEFAULTS = {
  API_BASE_URL: "http://127.0.0.1:5080",
  IDENTITY_BASE_URL: "http://127.0.0.1:5081",
} as const;

/** The App Link's path, on the web application's hostname (ADR-ARCH-088): the web application has no page there. */
const SIGN_IN_RETURN_PATH = "/field/sign-in/return";

const VARIANTS: readonly AppVariant[] = ["development", "staging"];

export class AppConfigError extends Error {
  override name = "AppConfigError";
}

type Env = Record<string, string | undefined>;

function address(env: Env, name: keyof typeof DEVELOPMENT_DEFAULTS, variant: AppVariant): string {
  const value = env[name] || (variant === "development" ? DEVELOPMENT_DEFAULTS[name] : undefined);
  if (value === undefined) {
    throw new AppConfigError(`${name} must be set for the ${variant} variant (EAS environment "preview"); it is not set.`);
  }
  let url: URL;
  try {
    url = new URL(value);
  } catch {
    throw new AppConfigError(`${name} must be an absolute URL; it is not.`);
  }
  if (url.username || url.password || url.search || url.hash || /[?#]/.test(value)) {
    throw new AppConfigError(
      `${name} must not carry a user name, a password, a query string or a fragment: \`extra\` is embedded in the application.`,
    );
  }
  const allowed = variant === "staging" ? ["https:"] : ["https:", "http:"];
  if (!allowed.includes(url.protocol)) {
    const expected = variant === "staging" ? "an https URL" : "an http or https URL";
    throw new AppConfigError(`${name} must be ${expected} for the ${variant} variant; its scheme is ${url.protocol}`);
  }
  return url.href.replace(/\/+$/, "");
}

/**
 * The sign-in's return: `https`, on a hostname other than the identity host's (ADR-ARCH-059 decision 5).
 * An origin alone, without a port: Android verifies an App Link on the hostname's own `https` port.
 */
function signInReturnUrl(env: Env, variant: AppVariant, identityBaseUrl: string): string | undefined {
  const value = env.WEB_BASE_URL;
  if (!value) {
    if (variant === "development") return undefined;
    throw new AppConfigError(`WEB_BASE_URL must be set for the ${variant} variant (EAS environment "preview"); it is not set.`);
  }
  let url: URL | undefined;
  try {
    url = new URL(value);
  } catch {
    url = undefined;
  }
  if (!url || url.protocol !== "https:" || url.port || url.pathname !== "/" || url.username || url.password || /[?#]/.test(value)) {
    throw new AppConfigError("WEB_BASE_URL must be an https origin alone: no port, path, user name, password, query string or fragment.");
  }
  const identity = new URL(identityBaseUrl);
  if (identity.protocol !== "https:") {
    throw new AppConfigError("IDENTITY_BASE_URL must be an https URL when WEB_BASE_URL is set: a sign-in never goes over http.");
  }
  if (identity.hostname === url.hostname) {
    throw new AppConfigError("WEB_BASE_URL must be on another hostname than IDENTITY_BASE_URL (ADR-ARCH-059 decision 5).");
  }
  return `${url.origin}${SIGN_IN_RETURN_PATH}`;
}

export function resolveAppConfig(env: Env): ResolvedAppConfig {
  const raw = env.APP_VARIANT || "development";
  if (!VARIANTS.includes(raw as AppVariant)) {
    throw new AppConfigError(`APP_VARIANT must be one of ${VARIANTS.join(", ")}; it is ${JSON.stringify(raw)}.`);
  }
  const variant = raw as AppVariant;
  const easProjectId = env.EAS_PROJECT_ID || undefined;
  if (variant === "staging" && !easProjectId) {
    throw new AppConfigError(
      "EAS_PROJECT_ID must be set for the staging variant: the maintainer sets it from the Expo project (apps/mobile/CLAUDE.md, Delivery).",
    );
  }
  const identityBaseUrl = address(env, "IDENTITY_BASE_URL", variant);
  const returnUrl = signInReturnUrl(env, variant, identityBaseUrl);
  return {
    variant,
    androidPackage: `${BASE_APPLICATION_ID}.${variant === "staging" ? "staging" : "dev"}`,
    apiBaseUrl: address(env, "API_BASE_URL", variant),
    identityBaseUrl,
    ...(returnUrl && { signInReturnUrl: returnUrl }),
    ...(easProjectId && { easProjectId }),
  };
}
