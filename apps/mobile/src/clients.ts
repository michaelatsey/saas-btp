import { type Client as ApiClient, createClient as createApiClient, createConfig as createApiConfig } from "@saas-btp/api-client/client";
import {
  type Client as IdentityClient,
  createClient as createIdentityClient,
  createConfig as createIdentityConfig,
} from "@saas-btp/identity-client/client";

import type { RuntimeConfig } from "./config";

// The generated clients (ADR-ARCH-059 decision 11), on the platform's fetch: no HTTP library. Metro
// and Jest (babel-preset-expo) transpile the packages' TypeScript source; their extensionless
// relative imports resolve as Metro resolves the application's own.
export type Clients = { api: ApiClient; identity: IdentityClient };

export function createClients(config: RuntimeConfig, fetchImpl?: typeof fetch): Clients {
  return {
    api: createApiClient(createApiConfig({ baseUrl: config.apiBaseUrl, ...(fetchImpl && { fetch: fetchImpl }) })),
    identity: createIdentityClient(createIdentityConfig({ baseUrl: config.identityBaseUrl, ...(fetchImpl && { fetch: fetchImpl }) })),
  };
}
