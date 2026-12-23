import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { browserAddress } from "../../src/server/browser-address";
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
