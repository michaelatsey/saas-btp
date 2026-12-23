import type { NextRequest } from "next/server";

import { clientAddressProof } from "@/server/bff/client-address-proof";
import { forward } from "@/server/bff/forward";
import { freshSession } from "@/server/bff/refresh";
import { tokenEndpoint } from "@/server/bff/token-endpoint";
import { browserAddress } from "@/server/browser-address";
import { serverClients } from "@/server/clients";
import { readSignInConfig } from "@/server/config";
import { sessionStore } from "@/server/session";
import { readSessionId } from "@/server/session/cookie";

// The BFF's forwarding Route Handler (ADR-ARCH-059 decisions 3 and 6): `/bff/api/<path>` to the
// API's `/api/v1/<path>`, `/bff/identity/<path>` to the identity host's `/api/v1/<path>`, with the
// session the cookie names. The rules are src/server/bff/forward.ts's.
function handle(request: NextRequest): Promise<Response> {
  return forward(request, {
    clients: serverClients(),
    readSession: (req) => {
      const id = readSessionId(req);
      return id === undefined ? undefined : sessionStore().read(id);
    },
    freshSession: (session, target) => freshSession(session, target, { store: sessionStore(), tokens: tokenEndpoint }),
    browserAddress,
    proveAddress: (address, accessToken) => clientAddressProof(readSignInConfig(), address, accessToken),
  });
}

export { handle as DELETE, handle as GET, handle as PATCH, handle as POST, handle as PUT };
