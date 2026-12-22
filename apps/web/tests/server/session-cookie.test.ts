import { NextRequest, NextResponse } from "next/server";
import { describe, expect, it } from "vitest";

import {
  clearLoginCookie,
  clearSessionCookie,
  LOGIN_COOKIE,
  readLoginId,
  readSessionId,
  SESSION_COOKIE,
  setLoginCookie,
  setSessionCookie,
} from "../../src/server/session/cookie";

// The session cookie of ADR-ARCH-059 decision 6 (RFC 10017 §6.1.3.2): `Secure`, `HttpOnly`,
// `SameSite=Strict`, the `__Host-Http-` prefix, and the session's identifier as its only content.

const ID = "q7Lw1x0nYQ0r8m2c3D4e5F6g7H8i9J0k1L2m3N4o5P6";
const NOW = 1_700_000_000_000;

function setCookieLine(response: NextResponse): string {
  const lines = response.headers.getSetCookie();
  expect(lines).toHaveLength(1);
  return lines[0];
}

function parse(line: string) {
  const [pair, ...rest] = line.split(";").map((part) => part.trim());
  const separator = pair.indexOf("=");
  const attributes = new Map<string, string>();
  for (const attribute of rest) {
    const eq = attribute.indexOf("=");
    const name = (eq === -1 ? attribute : attribute.slice(0, eq)).toLowerCase();
    attributes.set(name, eq === -1 ? "" : attribute.slice(eq + 1));
  }
  return { name: pair.slice(0, separator), value: pair.slice(separator + 1), attributes };
}

describe("the session cookie", () => {
  it("is named with the __Host-Http- prefix", () => {
    expect(SESSION_COOKIE).toBe("__Host-Http-session");
    expect(SESSION_COOKIE.startsWith("__Host-Http-")).toBe(true);
  });

  it("is Secure, HttpOnly, SameSite=Strict, Path=/ and has no Domain, and carries only the identifier", () => {
    const response = NextResponse.json({});
    setSessionCookie(response, { id: ID, expiresAt: NOW + 30 * 24 * 3600 * 1000 }, NOW);
    const cookie = parse(setCookieLine(response));
    expect(cookie.name).toBe("__Host-Http-session");
    expect(cookie.value).toBe(ID);
    expect(cookie.attributes.has("secure")).toBe(true);
    expect(cookie.attributes.has("httponly")).toBe(true);
    expect(cookie.attributes.get("samesite")?.toLowerCase()).toBe("strict");
    expect(cookie.attributes.get("path")).toBe("/");
    expect(cookie.attributes.has("domain")).toBe(false);
    expect(cookie.attributes.has("partitioned")).toBe(false);
    expect(cookie.attributes.get("max-age")).toBe(String(30 * 24 * 3600));
    // Next.js writes `Expires` alongside `Max-Age`, for browsers that read only the former.
    expect([...cookie.attributes.keys()].sort()).toEqual(["expires", "httponly", "max-age", "path", "samesite", "secure"]);
    expect(Number.isNaN(Date.parse(cookie.attributes.get("expires") ?? ""))).toBe(false);
  });

  it("lives no longer than the session: its Max-Age is the session's remaining lifetime", () => {
    const response = NextResponse.json({});
    setSessionCookie(response, { id: ID, expiresAt: NOW + 90_500 }, NOW);
    expect(parse(setCookieLine(response)).attributes.get("max-age")).toBe("90");
  });

  it("is cleared with the same name and attributes and an immediate expiry", () => {
    const response = NextResponse.json({});
    clearSessionCookie(response);
    const cookie = parse(setCookieLine(response));
    expect(cookie.name).toBe("__Host-Http-session");
    expect(cookie.value).toBe("");
    expect(cookie.attributes.get("max-age")).toBe("0");
    expect(cookie.attributes.has("secure")).toBe(true);
    expect(cookie.attributes.has("httponly")).toBe(true);
    expect(cookie.attributes.get("samesite")?.toLowerCase()).toBe("strict");
    expect(cookie.attributes.get("path")).toBe("/");
  });

  it("is read back from a request, and no other cookie stands for it", () => {
    const withCookie = new NextRequest("https://web.example.test/", { headers: { cookie: `${SESSION_COOKIE}=${ID}; other=1` } });
    expect(readSessionId(withCookie)).toBe(ID);
    const withoutPrefix = new NextRequest("https://web.example.test/", { headers: { cookie: `session=${ID}` } });
    expect(readSessionId(withoutPrefix)).toBeUndefined();
  });
});

// The login transaction's cookie (ADR-ARCH-059 decision 6): `SameSite=Lax`, since the callback is a
// navigation coming from the identity host.
describe("the login cookie", () => {
  it("is Secure, HttpOnly, SameSite=Lax, Path=/ and has no Domain, and is cleared with the same attributes", () => {
    const set = NextResponse.json({});
    setLoginCookie(set, ID, 3_600_000);
    const cleared = NextResponse.json({});
    clearLoginCookie(cleared);
    for (const [response, value, maxAge] of [[set, ID, "3600"], [cleared, "", "0"]] as const) {
      const cookie = parse(setCookieLine(response));
      expect(cookie.name).toBe("__Host-Http-login");
      expect(cookie.value).toBe(value);
      expect(cookie.attributes.get("max-age")).toBe(maxAge);
      expect(cookie.attributes.get("samesite")?.toLowerCase()).toBe("lax");
      expect(cookie.attributes.get("path")).toBe("/");
      // Next.js writes `Expires` alongside a `Max-Age` other than 0 only.
      expect([...cookie.attributes.keys()].filter((name) => name !== "expires").sort()).toEqual(["httponly", "max-age", "path", "samesite", "secure"]);
    }
  });

  it("is read back from a request, apart from the session's", () => {
    const request = new NextRequest("https://web.example.test/", { headers: { cookie: `${LOGIN_COOKIE}=${ID}` } });
    expect(readLoginId(request)).toBe(ID);
    expect(readSessionId(request)).toBeUndefined();
  });
});
