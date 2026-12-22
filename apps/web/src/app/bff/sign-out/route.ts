import type { NextRequest } from "next/server";

import { signOut } from "@/server/bff/sign-out";

// A person signs out of the web application on this device (src/server/bff/sign-out.ts).
export function POST(request: NextRequest): Promise<Response> {
  return signOut(request);
}
