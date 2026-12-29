import type { NextRequest } from "next/server";

import { found } from "@/server/bff/founding";
import { tokenEndpoint } from "@/server/bff/token-endpoint";
import { requestArrivedAt } from "@/server/browser-address";
import { serverClients } from "@/server/clients";
import { sessionStore } from "@/server/session";
import { readSessionId } from "@/server/session/cookie";

// A company is founded for the account that asked it, with a token refreshed for the request
// (src/server/bff/founding.ts).
export function POST(request: NextRequest): Promise<Response> {
  return found(request, {
    clients: serverClients(),
    store: sessionStore,
    sessionId: readSessionId,
    tokens: tokenEndpoint,
    arrivedAt: requestArrivedAt,
  });
}
