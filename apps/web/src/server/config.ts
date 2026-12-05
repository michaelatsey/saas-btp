import "server-only";

// The web application's server configuration, read from its environment at runtime: never
// `NEXT_PUBLIC_`, so no value is inlined in a browser bundle (ADR-ARCH-059 decision 3). Local values:
// `.env.example`; staging and production set the variables where the server runs.
export type ServerConfig = {
  /** The API host's base URL; the generated paths start with `/api/v1`. */
  apiBaseUrl: string;
  /** The identity host's base URL; the generated paths start with `/api/v1`. */
  identityBaseUrl: string;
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
  return url.href.replace(/\/+$/, "");
}

export function readServerConfig(env: Record<string, string | undefined> = process.env): ServerConfig {
  return {
    apiBaseUrl: baseUrl(env, "API_BASE_URL"),
    identityBaseUrl: baseUrl(env, "IDENTITY_BASE_URL"),
  };
}
