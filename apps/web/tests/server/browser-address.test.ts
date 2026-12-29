import { once } from "node:events";
import { createServer, request as httpRequest } from "node:http";
import type { AddressInfo } from "node:net";

import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { browserAddress, captureConnections } from "../../src/server/browser-address";
import { ServerConfigError } from "../../src/server/config";
import { BROWSER, fromConnection, PROXY } from "../support/connection";

// The browser's address (ADR-ARCH-086 decision 1): the last value of X-Forwarded-For as received,
// from the known proxy only. Everything before it is the visitor's own writing.

beforeEach(() => void vi.stubEnv("WEB_KNOWN_PROXY", PROXY));
afterEach(() => void vi.unstubAllEnvs());

describe("the browser's address", () => {
  it.each([
    ["alone", BROWSER, BROWSER],
    ["after a value the visitor forged", `6.6.6.6, ${BROWSER}`, BROWSER],
    ["after a quote the visitor never closes", `"6.6.6.6,${BROWSER}`, BROWSER],
    ["on the last of several lines", ["6.6.6.6", `7.7.7.7, ${BROWSER}`], BROWSER],
    ["an IPv6 address, in its canonical form", "2001:DB8:0:0::7", "2001:db8::7"],
    ["an IPv4 address mapped to IPv6", "::ffff:198.51.100.23", BROWSER],
    ["the same in hexadecimal", "::ffff:c633:6417", BROWSER],
  ])("is the last value: %s", (_, forwardedFor, expected) => {
    expect(fromConnection({ forwardedFor }, () => browserAddress())).toBe(expected);
  });

  it.each([
    ["no header", []],
    ["an empty header", ""],
    ["a trailing comma", `${BROWSER},`],
    ["an empty last line", [BROWSER, ""]],
    ["a port", `${BROWSER}:443`],
    ["a quoted value", `"${BROWSER}"`],
    ["a zone", "fe80::1%eth0"],
    ["a leading zero", "010.0.0.2"],
    ["a shortened address", "198.51.23"],
    ["not an address", "6.6.6.6, unknown"],
  ])("is not known with %s, and no earlier value is used", (_, forwardedFor) => {
    expect(fromConnection({ forwardedFor }, () => browserAddress())).toBeUndefined();
  });

  it("is not known from any other peer, whatever it sends", () => {
    expect(fromConnection({ peer: "192.0.2.2" }, () => browserAddress())).toBeUndefined();
  });

  it("is not known outside a request", () => {
    expect(browserAddress()).toBeUndefined();
  });

  it.each(["::ffff:192.0.2.1", PROXY])("knows the proxy whose socket says %s", (peer) => {
    expect(fromConnection({ peer }, () => browserAddress())).toBe(BROWSER);
  });

  it("stays each request's own while several overlap", async () => {
    const seen = await Promise.all(
      Array.from({ length: 50 }, (_, index) =>
        fromConnection(index % 5 === 0 ? { peer: "192.0.2.2" } : { forwardedFor: `198.51.100.${index}` }, async () => {
          await new Promise((resolve) => setTimeout(resolve, (index * 7) % 11));
          return browserAddress();
        }),
      ),
    );
    expect(seen).toEqual(seen.map((_, index) => (index % 5 === 0 ? undefined : `198.51.100.${index}`)));
  });
});

// Next.js gives a Route Handler nothing before the body is whole, since src/proxy.ts runs first: the limit
// is on Node.js's own server.
describe("BP001_AC_10: a founding whose body is not whole 31 s after the request arrived", () => {
  async function sent(path: string, { whole = false, method = "POST" } = {}) {
    captureConnections();
    const server = createServer((request, response) => {
      request.on("error", () => {});
      request.resume().on("end", () => setImmediate(() => void (path.endsWith("held") ? 0 : response.end("ok"))));
    }).listen(0, "127.0.0.1");
    await once(server, "listening");
    const arrived = once(server, "request");
    const client = httpRequest({ port: (server.address() as AddressInfo).port, host: "127.0.0.1", method, path, headers: { "content-length": "10" } });
    let state = "open";
    const over = new Promise<void>((resolve) => {
      client.on("response", (response) => {
        state = "answered";
        response.resume();
        resolve();
      });
      client.on("error", () => {
        state = "closed";
        resolve();
      });
    });
    client.write(whole ? "0123456789" : "01234");
    await arrived;
    const settled = async () => {
      await Promise.race([over, new Promise((resolve) => setImmediate(() => setImmediate(resolve)))]);
      await new Promise((resolve) => setImmediate(resolve));
      return state;
    };
    return { over, settled, finish: () => client.end("56789"), state: () => state, stop: () => (client.destroy(), server.closeAllConnections(), server.close()) };
  }

  beforeEach(() => void vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout"] }));
  afterEach(() => void vi.useRealTimers());

  it.each(["/bff/founding", "/bff/founding?a=1"])("has its connection closed then, and not before: %s", async (path) => {
    const asked = await sent(path);
    vi.advanceTimersByTime(30_999);
    expect(await asked.settled()).toBe("open");
    vi.advanceTimersByTime(1);
    await asked.over;
    expect(asked.state()).toBe("closed");
    asked.stop();
  });

  it("is answered when its body ends in time, and no timer is left", async () => {
    const asked = await sent("/bff/founding");
    vi.advanceTimersByTime(30_000);
    asked.finish();
    await asked.over;
    expect(asked.state()).toBe("answered");
    expect(vi.getTimerCount()).toBe(0);
    asked.stop();
  });

  it.each(["/bff/founding/opening", "/bff/api/workspaces"])("leaves the other routes as they were: %s", async (path) => {
    const asked = await sent(path);
    vi.advanceTimersByTime(60_000);
    expect(await asked.settled()).toBe("open");
    asked.stop();
  });
});

describe("WEB_KNOWN_PROXY", () => {
  it.each([undefined, "", "proxy.internal", "192.0.2.1, 192.0.2.2", "192.0.2.0/24", "192.0.2.1:80"])("is refused when it is %j, named and never shown", (value) => {
    vi.stubEnv("WEB_KNOWN_PROXY", value);
    const read = () => fromConnection({}, () => browserAddress());
    expect(read).toThrow(ServerConfigError);
    expect(read).toThrow("WEB_KNOWN_PROXY");
    if (value) expect(read).not.toThrow(value);
  });

  it("may be left out in `next dev` only: the address is then the socket's peer", () => {
    vi.stubEnv("WEB_KNOWN_PROXY", undefined);
    vi.stubEnv("NODE_ENV", "development");
    expect(fromConnection({ peer: "::1" }, () => browserAddress())).toBe("::1");
    vi.stubEnv("WEB_KNOWN_PROXY", "not-an-address");
    expect(() => fromConnection({}, () => browserAddress())).toThrow("WEB_KNOWN_PROXY");
  });
});
