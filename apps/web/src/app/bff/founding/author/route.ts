import type { NextRequest } from "next/server";

import { foundingAuthor } from "@/server/bff/founding";
import { sessionStore } from "@/server/session";
import { readSessionId } from "@/server/session/cookie";

// Who is signed in, as a founding page compares it (src/server/bff/founding.ts).
export function GET(request: NextRequest): Response {
  return foundingAuthor(request, { store: sessionStore, sessionId: readSessionId });
}
