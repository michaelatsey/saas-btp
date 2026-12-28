import { createPrivateKey, randomBytes } from "node:crypto";

import { expect, test } from "@playwright/test";

import { signInBucket } from "../src/server/session/store";
import { connections, send, skipProxy } from "./raw";
import { ADDRESSES } from "./test";

// The limit on the sign-ins one address starts, in the built server (ADR-ARCH-086 decision 2). The
// counters are computed here with the run's own key, so that the two addresses do not share one.
test("one address is refused past its limit, with the proxy skipped too, while another starts", async () => {
  const key = createPrivateKey(process.env.E2E_CLIENT_PRIVATE_KEY!);
  const bucket = (address: string) => signInBucket(address, key);
  // Drawn, since the counters outlive one project's run; never the browsers' of the other tests.
  const draw = () => new URL(`http://[2001:db8::${randomBytes(2).toString("hex")}:${randomBytes(2).toString("hex")}]`).hostname.slice(1, -1);
  const taken = new Set([...ADDRESSES, "198.51.100.40"].map(bucket));
  const pick = () => {
    let address = draw();
    while (taken.has(bucket(address))) address = draw();
    taken.add(bucket(address));
    return address;
  };
  const [first, second] = [pick(), pick()];
  const agent = connections(1);
  const start = (address: string, headers: Record<string, string> = {}) =>
    send({ method: "POST", path: "/bff/sign-in", forwardedFor: [`6.6.6.6, ${address}`], headers, agent });

  try {
    const from = Date.now();
    let admitted = 0;
    let answer = await start(first);
    for (; answer.status === 200 && admitted < 400; answer = await start(first)) admitted += 1;
    expect(admitted).toBeGreaterThanOrEqual(200);
    expect(admitted).toBeLessThanOrEqual(200 + Math.ceil((Date.now() - from) / 18_000));

    for (const refused of [answer, await start(first, skipProxy())]) {
      expect([refused.status, refused.body]).toEqual([429, ""]);
      expect(refused.headers["set-cookie"]).toBeUndefined();
      expect(Number(refused.headers["retry-after"])).toBeGreaterThanOrEqual(1);
      expect(Number(refused.headers["retry-after"])).toBeLessThanOrEqual(18);
    }
    const other = await start(second);
    expect(other.status).toBe(200);
    expect(other.headers["set-cookie"]).toHaveLength(1);
  } finally {
    agent.destroy();
  }
});
