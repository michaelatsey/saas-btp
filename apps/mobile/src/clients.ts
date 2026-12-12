import { type Client as ApiClient, createClient as createApiClient, createConfig as createApiConfig } from "@saas-btp/api-client/client";
import {
  type Client as IdentityClient,
  createClient as createIdentityClient,
  createConfig as createIdentityConfig,
} from "@saas-btp/identity-client/client";
import { createContext, useContext } from "react";

import type { RuntimeConfig } from "@/config/runtime-config";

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

/** The application's clients, provided by src/app/_layout.tsx; null only outside it. */
export const ClientsContext = createContext<Clients | null>(null);

export function useClients(): Clients {
  const clients = useContext(ClientsContext);
  if (!clients) throw new Error("useClients: no ClientsContext above this component (src/app/_layout.tsx).");
  return clients;
}
