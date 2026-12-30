import { type NextRequest, NextResponse } from "next/server";

import { FOUNDING_PATH, opensFoundingPage } from "@/lib/founding-page";
import { csrfRefusal } from "@/server/bff/csrf";

// Runs before every route (no `matcher`): a state-changing request without `X-CSRF: 1` is refused
// before any Route Handler, page or Server Function runs (ADR-ARCH-059 decision 6). Server
// Functions and form actions send no such header, so they are refused by design: a state change
// goes through the BFF's Route Handlers with the header (apps/web/CLAUDE.md, ADR-ARCH-064).
//
// The founding page, while it is closed, is answered here by a 404: a page's own `notFound()` comes once the answer
// has begun with a 200 (Next.js docs, loading, "Status codes"). The page makes the same check again
// (src/features/found-company/founding-gate.tsx), as ADR-ARCH-068 decision 2 asks.
export function proxy(request: NextRequest) {
  const refusal = csrfRefusal(request);
  if (refusal) return refusal;
  if (request.nextUrl.pathname === FOUNDING_PATH && !opensFoundingPage(process.env.FOUNDING_PAGE_OPEN)) {
    return NextResponse.rewrite(new URL("/_not-found", request.url));
  }
  return NextResponse.next();
}
