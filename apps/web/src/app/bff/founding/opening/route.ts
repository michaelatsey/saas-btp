import type { NextRequest } from "next/server";

import { openFounding } from "@/server/bff/founding-opening";
import { freshSession } from "@/server/bff/refresh";
import { tokenEndpoint } from "@/server/bff/token-endpoint";
import { serverClients } from "@/server/clients";
import { sessionStore } from "@/server/session";
import { readSessionId } from "@/server/session/cookie";

// What a founding page needs before its form (src/server/bff/founding-opening.ts).
export function POST(request: NextRequest): Promise<Response> {
  return openFounding(request, {
    clients: serverClients(),
    store: sessionStore,
    sessionId: readSessionId,
    freshSession: (session) => freshSession(session, "api", { store: sessionStore(), tokens: tokenEndpoint }),
  });
}
