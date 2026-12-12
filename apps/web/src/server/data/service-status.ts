import "server-only";

import { ping } from "@saas-btp/api-client";
import type { Client } from "@saas-btp/api-client/client";

import { serverClients } from "../clients";

export type ApiStatus = "available" | "unavailable";

/**
 * Whether the API answers its anonymous `GET /api/v1/ping` within `timeoutMs`, with its own answer:
 * a 2xx whose JSON body is `{ "status": "ok" }`. Anything else (an error status, a body the client
 * cannot parse, a proxy's page, a timeout, no network) is "unavailable".
 */
export async function readApiStatus(client: Client = serverClients().api, timeoutMs = 3000): Promise<ApiStatus> {
  try {
    const { data, error, response } = await ping({ client, signal: AbortSignal.timeout(timeoutMs) });
    return response?.ok && error === undefined && data?.status === "ok" ? "available" : "unavailable";
  } catch {
    return "unavailable";
  }
}
