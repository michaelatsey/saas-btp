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

/** The path of the identity host's operations of the signed-in person (BP-002 contract.md §3). */
const PERSON_PATH = ["api", "v1", "me"];

/** The segments of a parsed address, decoded; its `.` and `..` are already resolved. */
function segmentsOf(url: URL): string[] {
  const segments = url.pathname.split("/").slice(1).map(decodeURIComponent);
  // A separator inside a segment could lead elsewhere once a server decodes it.
  if (segments.some((segment) => /[/\\]/.test(segment))) throw new Error("The identity client refuses an encoded separator in a path.");
  return segments;
}

/**
 * Whether a request of the identity client is one of the signed-in person's. Throws for an address
 * outside the configured one, its origin and its whole path, so that nothing is sent there.
 */
function isPersonRequest(address: string, identityBaseUrl: string): boolean {
  const base = new URL(identityBaseUrl);
  const basePath = segmentsOf(base).filter((segment) => segment !== "");
  const url = new URL(address);
  const path = segmentsOf(url);
  if (url.origin !== base.origin || !basePath.every((segment, i) => path[i] === segment)) {
    throw new Error("The identity client sends nothing outside the configured identity address.");
  }
  const operation = path.slice(basePath.length);
  return operation.length > PERSON_PATH.length && PERSON_PATH.every((segment, i) => operation[i] === segment);
}

/**
 * @param identityToken The signed-in person's token for the identity host, which every request of its
 *   client under `/api/v1/me/` carries; the others are anonymous. It throws when there is none or no
 *   connection, and the request is not sent.
 */
export function createClients(config: RuntimeConfig, fetchImpl?: typeof fetch, identityToken?: () => Promise<string>): Clients {
  const clients = {
    api: createApiClient(createApiConfig({ baseUrl: config.apiBaseUrl, ...(fetchImpl && { fetch: fetchImpl }) })),
    identity: createIdentityClient(createIdentityConfig({ baseUrl: config.identityBaseUrl, ...(fetchImpl && { fetch: fetchImpl }) })),
  };
  if (identityToken) {
    clients.identity.interceptors.request.use(async (request) => {
      if (isPersonRequest(request.url, config.identityBaseUrl)) request.headers.set("Authorization", `Bearer ${await identityToken()}`);
      return request;
    });
  }
  return clients;
}

/** The application's clients, provided by src/app/_layout.tsx; null only outside it. */
export const ClientsContext = createContext<Clients | null>(null);

export function useClients(): Clients {
  const clients = useContext(ClientsContext);
  if (!clients) throw new Error("useClients: no ClientsContext above this component (src/app/_layout.tsx).");
  return clients;
}
