import "server-only";

import { createPrivateKey, type KeyObject } from "node:crypto";
import { isAbsolute } from "node:path";

import { opensFoundingPage } from "@/lib/founding-page";

import { normalizeIpAddress } from "./ip-address";

// The web application's server configuration, read from its environment at runtime: never
// `NEXT_PUBLIC_`, so no value is inlined in a browser bundle (ADR-ARCH-059 decision 3). Local values:
// `.env.example`; staging and production set the variables where the server runs.
export type ServerConfig = {
  /** The API host's base URL; the generated paths start with `/api/v1`. */
  apiBaseUrl: string;
  /** The identity host's base URL; the generated paths start with `/api/v1`. */
  identityBaseUrl: string;
  /**
   * The absolute path of the BFF's session database, a SQLite file (ADR-ARCH-064): on the
   * deployment's volume in staging and production, so that sessions survive a restart.
   */
  sessionDatabasePath: string;
};

export class ServerConfigError extends Error {
  override name = "ServerConfigError";
}

function baseUrl(env: Record<string, string | undefined>, name: string): string {
  const value = env[name];
  let url: URL;
  try {
    url = new URL(value ?? "");
  } catch {
    throw new ServerConfigError(`${name} must be an absolute http or https URL; it is ${value === undefined ? "not set" : JSON.stringify(value)}.`);
  }
  if (url.protocol !== "https:" && url.protocol !== "http:") {
    throw new ServerConfigError(`${name} must be an absolute http or https URL; it is ${JSON.stringify(value)}.`);
  }
  // The BFF forwards to `<base>/api/v1/...` and checks the destination's origin and path
  // (src/server/bff/forward.ts): a base URL is the host's origin alone, so that `/api/v1` is the
  // host's own (ADR-ARCH-059 decision 6).
  if (url.pathname !== "/" || url.search !== "" || url.hash !== "" || url.username !== "" || url.password !== "") {
    throw new ServerConfigError(`${name} must be the host's origin alone, with no path, query, fragment or credentials; it is ${JSON.stringify(value)}.`);
  }
  return url.origin;
}

function absolutePath(env: Record<string, string | undefined>, name: string): string {
  const value = env[name];
  if (!value || !isAbsolute(value)) {
    throw new ServerConfigError(`${name} must be an absolute path; it is ${value === undefined ? "not set" : JSON.stringify(value)}.`);
  }
  return value;
}

export function readServerConfig(env: Record<string, string | undefined> = process.env): ServerConfig {
  return {
    apiBaseUrl: baseUrl(env, "API_BASE_URL"),
    identityBaseUrl: baseUrl(env, "IDENTITY_BASE_URL"),
    sessionDatabasePath: absolutePath(env, "SESSION_DATABASE_PATH"),
  };
}

/**
 * The address of the reverse proxy this server's requests come from (ADR-ARCH-086 decision 1): one IP
 * address, not a secret. Read when the browser's address is first needed: a server without it serves
 * everything else. The refusal never shows the value.
 */
export function readKnownProxy(env: Record<string, string | undefined> = process.env): string {
  const value = env.WEB_KNOWN_PROXY;
  const address = normalizeIpAddress(value ?? "");
  if (address === undefined) throw new ServerConfigError(`WEB_KNOWN_PROXY must be the reverse proxy's one IP address; it is ${value ? "not one" : "not set"}.`);
  return address;
}

/**
 * Whether the founding page is open. Closed unless the setting says otherwise, and never a reason to refuse to
 * serve: a server without it answers that page's address « not found ».
 */
export function readFoundingPageOpen(env: Record<string, string | undefined> = process.env): boolean {
  return opensFoundingPage(env.FOUNDING_PAGE_OPEN);
}

// What signing in and refreshing a session need besides (ADR-ARCH-059 decision 6). Read when first
// used, not at start: a server without them serves everything else.
export type SignInConfig = {
  /** The web application's own public origin; no redirect is built from a request's Host. */
  webBaseUrl: string;
  /** `saasbtp-web`'s one redirect URI, which the identity host compares exactly. */
  redirectUri: string;
  identityBaseUrl: string;
  /** The private key the BFF signs its client assertions with: ECDSA on P-256. A secret. */
  privateKey: KeyObject;
};

const PRIVATE_KEY_PEM = /^\s*-----BEGIN ((?:EC )?PRIVATE KEY)-----[^-]+-----END \1-----\s*$/;

/** The refusal names the setting only: never its value, nor the cause, which could hold a part of it. */
function p256PrivateKey(env: Record<string, string | undefined>, name: string): KeyObject {
  const value = env[name];
  let key: KeyObject | undefined;
  if (value !== undefined && PRIVATE_KEY_PEM.test(value)) {
    try {
      key = createPrivateKey(value);
    } catch {
      key = undefined;
    }
  }
  if (key?.asymmetricKeyType !== "ec" || key.asymmetricKeyDetails?.namedCurve !== "prime256v1") {
    throw new ServerConfigError(`${name} must be one unencrypted PEM private key, of an ECDSA key on P-256; it is ${value === undefined ? "not set" : "not one"}.`);
  }
  return key;
}

export function readSignInConfig(env: Record<string, string | undefined> = process.env): SignInConfig {
  const webBaseUrl = baseUrl(env, "WEB_BASE_URL");
  return {
    webBaseUrl,
    redirectUri: `${webBaseUrl}/bff/sign-in/callback`,
    identityBaseUrl: baseUrl(env, "IDENTITY_BASE_URL"),
    privateKey: p256PrivateKey(env, "IDENTITY_CLIENT_PRIVATE_KEY"),
  };
}
