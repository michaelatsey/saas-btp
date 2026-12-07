import { type NextRequest, NextResponse } from "next/server";

import { csrfRefusal } from "./server/bff/csrf";

// Runs before every route (no `matcher`): a state-changing request without `X-CSRF: 1` is refused
// before any Route Handler, page or Server Function runs (ADR-ARCH-059 decision 6). Server
// Functions and form actions send no such header, so they are refused by design: a state change
// goes through the BFF's Route Handlers with the header (apps/web/CLAUDE.md, ADR-ARCH-064).
export function proxy(request: NextRequest) {
  return csrfRefusal(request) ?? NextResponse.next();
}
