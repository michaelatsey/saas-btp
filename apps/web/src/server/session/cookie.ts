import "server-only";

import type { NextRequest, NextResponse } from "next/server";

// The session cookie (ADR-ARCH-059 decision 6, RFC 10017 §6.1.3.2): `Secure`, `HttpOnly`,
// `SameSite=Strict`, `Path=/` and no `Domain`, as the `__Host-Http-` prefix requires, and the
// session's identifier as its only content: the tokens stay in the store (./store.ts).
export const SESSION_COOKIE = "__Host-Http-session";

const ATTRIBUTES = { secure: true, httpOnly: true, sameSite: "strict", path: "/" } as const;

/** Sets the cookie for a session, living no longer than the session itself. */
export function setSessionCookie(response: NextResponse, session: { id: string; expiresAt: number }, now: number = Date.now()): void {
  const maxAge = Math.max(0, Math.floor((session.expiresAt - now) / 1000));
  response.cookies.set(SESSION_COOKIE, session.id, { ...ATTRIBUTES, maxAge });
}

export function clearSessionCookie(response: NextResponse): void {
  response.cookies.set(SESSION_COOKIE, "", { ...ATTRIBUTES, maxAge: 0 });
}

export function readSessionId(request: NextRequest): string | undefined {
  return request.cookies.get(SESSION_COOKIE)?.value || undefined;
}

// The login cookie (ADR-ARCH-059 decision 6): the login transaction stays in the store, and the
// cookie holds its identifier only. `SameSite=Lax`, since the callback is a navigation coming from
// the identity host, which a `Strict` cookie would not accompany.
export const LOGIN_COOKIE = "__Host-Http-login";

const LOGIN_ATTRIBUTES = { ...ATTRIBUTES, sameSite: "lax" } as const;

export function setLoginCookie(response: NextResponse, id: string, lifetimeMs: number): void {
  response.cookies.set(LOGIN_COOKIE, id, { ...LOGIN_ATTRIBUTES, maxAge: Math.floor(lifetimeMs / 1000) });
}

export function clearLoginCookie(response: NextResponse): void {
  response.cookies.set(LOGIN_COOKIE, "", { ...LOGIN_ATTRIBUTES, maxAge: 0 });
}

export function readLoginId(request: NextRequest): string | undefined {
  return request.cookies.get(LOGIN_COOKIE)?.value || undefined;
}
