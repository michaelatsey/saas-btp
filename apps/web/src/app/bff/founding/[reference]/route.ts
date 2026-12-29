import type { NextRequest } from "next/server";

import { readFounding } from "@/server/bff/founding-opening";
import { freshSession } from "@/server/bff/refresh";
import { tokenEndpoint } from "@/server/bff/token-endpoint";
import { serverClients } from "@/server/clients";
import { sessionStore } from "@/server/session";
import { readSessionId } from "@/server/session/cookie";

// Whether a founding came to exist (src/server/bff/founding-opening.ts).
export async function GET(request: NextRequest, { params }: RouteContext<"/bff/founding/[reference]">): Promise<Response> {
  return readFounding(request, (await params).reference, {
    clients: serverClients(),
    store: sessionStore,
    sessionId: readSessionId,
    freshSession: (session) => freshSession(session, "api", { store: sessionStore(), tokens: tokenEndpoint }),
  });
}
