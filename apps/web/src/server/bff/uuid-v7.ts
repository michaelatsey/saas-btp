import "server-only";

import { randomBytes } from "node:crypto";

/**
 * A UUIDv7 (RFC 9562 §5.7): the time in milliseconds, then random bits. Node.js has its own only from 24.16,
 * and this application accepts 24.15 (ADR-ARCH-064).
 */
export function uuidV7(now: number = Date.now()): string {
  const bytes = randomBytes(16);
  bytes.writeUIntBE(now, 0, 6);
  bytes[6] = 0x70 | (bytes[6] & 0x0f);
  bytes[8] = 0x80 | (bytes[8] & 0x3f);
  const hex = bytes.toString("hex");
  return [hex.slice(0, 8), hex.slice(8, 12), hex.slice(12, 16), hex.slice(16, 20), hex.slice(20)].join("-");
}
