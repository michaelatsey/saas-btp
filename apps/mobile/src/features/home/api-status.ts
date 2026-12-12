import { ping } from "@saas-btp/api-client";
import type { Client } from "@saas-btp/api-client/client";

export type ApiStatus = "available" | "unavailable";

/**
 * Whether the API answers its anonymous `GET /api/v1/ping` within `timeoutMs` with its own answer: a
 * 2xx whose JSON body is `{ "status": "ok" }`, as apps/web reads it. Anything else (an error status, a
 * body the client cannot parse, a timeout, no network) is "unavailable".
 */
export async function readApiStatus(client: Client, timeoutMs = 3000): Promise<ApiStatus> {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), timeoutMs);
  try {
    const { data, error, response } = await ping({ client, signal: controller.signal });
    return response?.ok && error === undefined && data?.status === "ok" ? "available" : "unavailable";
  } catch {
    return "unavailable";
  } finally {
    clearTimeout(timer);
  }
}
