import "server-only";

import { isIP, SocketAddress } from "node:net";

const MAPPED_IPV4 = /^::ffff:(\d+\.\d+\.\d+\.\d+)$/;

/**
 * The one form of the IP address `text` writes in full, or undefined: an IPv6 address shortened as RFC
 * 5952 says, and an IPv4 address mapped to IPv6 as that IPv4 address. Nothing around it is accepted: no
 * port, no quote, no zone.
 */
export function normalizeIpAddress(text: string): string | undefined {
  const family = isIP(text);
  if (family === 4) return text;
  if (family === 0 || text.includes("%")) return undefined;
  const { address } = new SocketAddress({ address: text, family: "ipv6" });
  return MAPPED_IPV4.exec(address)?.[1] ?? address;
}
