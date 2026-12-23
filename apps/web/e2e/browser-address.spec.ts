import { expect, test } from "@playwright/test";

import { type Answer, connections, send, skipProxy, STUB } from "./raw";

// The browser's address in the built server (ADR-ARCH-086 decision 1): Next.js bundles what captures it
// apart from what reads it, and rewrites X-Forwarded-For, so only the build shows that each request
// proves its own to the identity host, the stub, which checks the proof.
const EDGE = "198.51.100.40";

const cookieOf = (answer: Answer, name: string) => {
  const line = answer.headers["set-cookie"]?.find((cookie) => cookie.startsWith(`${name}=`));
  return line!.split(";")[0];
};

/** Signs in without a browser: the session's cookie. */
async function signIn(): Promise<string> {
  const asked = await send({ method: "POST", path: "/bff/sign-in", forwardedFor: [EDGE] });
  expect(asked.status).toBe(200);
  const signedIn = await fetch((JSON.parse(asked.body) as { authorizationUrl: string }).authorizationUrl, { redirect: "manual" });
  const back = new URL(signedIn.headers.get("location")!);
  const called = await send({ path: back.pathname + back.search, headers: { cookie: cookieOf(asked, "__Host-Http-login") } });
  const completed = await send({ path: "/bff/sign-in/complete", headers: { cookie: cookieOf(called, "__Host-Http-login") } });
  return cookieOf(completed, "__Host-Http-session");
}

type Received = { method: string; url: string; address?: string };
/** The requests the identity host received whose path holds `mark`. */
const received = async (mark: string) =>
  ((await (await fetch(`${STUB}/__stub/person-requests`)).json()) as Received[]).filter(({ url }) => url.includes(mark));

let mark: string;
let cookie: string;
test.beforeEach(async ({}, testInfo) => {
  mark = `${testInfo.project.name}-${Date.now()}`;
  cookie = await signIn();
});

test("overlapping requests on reused connections, from the proxy and from another peer, each prove their own address or go nowhere", async () => {
  const proxy = connections(6);
  const stranger = connections(3, "127.0.0.2");
  try {
    const sent = await Promise.all(
      Array.from({ length: 120 }, async (_, n) => {
        const unknownPeer = n % 4 === 3;
        const address = n % 2 === 0 ? `203.0.113.${n}` : `2001:db8::${n.toString(16)}`;
        const answer = await send({
          method: "POST",
          path: `/bff/identity/me/codes?n=${mark}.${n}`,
          // Forged in the same line, in a line before, or behind a quote never closed.
          forwardedFor: [[`6.6.6.6, ${address}`], ["7.7.7.7", address], [`"6.6.6.6,${address}`]][n % 3],
          headers: { cookie, "x-saasbtp-client-address": "forged", ...(n % 5 === 0 && skipProxy()) },
          agent: unknownPeer ? stranger : proxy,
        });
        return { n, unknownPeer, address, answer };
      }),
    );
    for (const { n, unknownPeer, answer } of sent) expect(answer.status, String(n)).toBe(unknownPeer ? 503 : 202);
    // Reused: 30 requests over 3 connections at most, and 90 over 6.
    const ports = (stranger: boolean) => new Set(sent.filter(({ unknownPeer }) => unknownPeer === stranger).map(({ answer }) => answer.clientPort)).size;
    expect(ports(true)).toBeLessThanOrEqual(3);
    expect(ports(false)).toBeLessThanOrEqual(6);

    const expected = sent.filter(({ unknownPeer }) => !unknownPeer).map(({ n, address }) => ({ url: `/api/v1/me/codes?n=${mark}.${n}`, address }));
    const byUrl = (a: { url: string }, b: { url: string }) => a.url.localeCompare(b.url);
    const seen = (await received(mark)).map(({ url, address }) => ({ url, address }));
    expect(seen.sort(byUrl)).toEqual(expected.sort(byUrl));
  } finally {
    proxy.destroy();
    stranger.destroy();
  }
});

test("without an address the edge wrote, nothing reaches the identity host", async () => {
  const cases: string[][] = [[], [""], [`${EDGE},`], [`${EDGE}, unknown`], [`${EDGE}:443`], [EDGE, ""]];
  for (const [index, forwardedFor] of cases.entries()) {
    for (const headers of [{ cookie }, { cookie, ...skipProxy() }]) {
      const answer = await send({ path: `/bff/identity/me/means?n=${mark}.${index}`, forwardedFor, headers });
      expect([answer.status, answer.body], JSON.stringify(forwardedFor)).toEqual([503, ""]);
    }
  }
  expect(await received(mark)).toEqual([]);
});

test("signing out from a peer that is not the proxy asks the identity host nothing, and ends the session here", async () => {
  const before = (await received("sessions/current")).length;
  const stranger = connections(1, "127.0.0.2");
  try {
    const left = await send({ method: "POST", path: "/bff/sign-out", forwardedFor: [EDGE], headers: { cookie }, agent: stranger });
    expect([left.status, JSON.parse(left.body)]).toEqual([200, { identityHost: "unconfirmed" }]);
  } finally {
    stranger.destroy();
  }
  expect(await received("sessions/current")).toHaveLength(before);
  expect((await send({ path: "/bff/identity/me/means", forwardedFor: [EDGE], headers: { cookie } })).status).toBe(401);
});
