import "server-only";

import { type Client as ApiClient, createClient as createApiClient, createConfig as createApiConfig } from "@saas-btp/api-client/client";
import {
  type Client as IdentityClient,
  createClient as createIdentityClient,
  createConfig as createIdentityConfig,
} from "@saas-btp/identity-client/client";

import { readServerConfig, type ServerConfig } from "./config";

// The generated clients, used by the web application's server only (ADR-ARCH-059 decision 11): the
// browser never imports them (eslint.config.mjs, `server-only`).
export type ServerClients = { api: ApiClient; identity: IdentityClient };

export function createServerClients(config: Pick<ServerConfig, "apiBaseUrl" | "identityBaseUrl">, fetchImpl?: typeof fetch): ServerClients {
  return {
    api: createApiClient(createApiConfig({ baseUrl: config.apiBaseUrl, ...(fetchImpl && { fetch: fetchImpl }) })),
    identity: createIdentityClient(createIdentityConfig({ baseUrl: config.identityBaseUrl, ...(fetchImpl && { fetch: fetchImpl }) })),
  };
}

/** Both clients, configured from the environment as it is when the request is served. */
export function serverClients(): ServerClients {
  return createServerClients(readServerConfig());
}
