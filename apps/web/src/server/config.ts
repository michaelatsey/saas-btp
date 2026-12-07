import "server-only";

import { isAbsolute } from "node:path";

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
