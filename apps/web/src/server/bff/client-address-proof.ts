import "server-only";

import { createHash } from "node:crypto";

import type { SignInConfig } from "../config";
import { signClientJwt } from "./client-jwt";

/** The header the identity host reads the proof from, on the requests of the web client's sessions only. */
export const CLIENT_ADDRESS_HEADER = "X-SaasBtp-Client-Address";

/**
 * The proof of the browser's address on a request sent to the identity host with `accessToken`
 * (ADR-ARCH-086 decision 1): it serves with that token only, by its digest, as RFC 9449 §4.2 defines `ath`.
 */
export function clientAddressProof(
  config: Pick<SignInConfig, "identityBaseUrl" | "privateKey">,
  address: string,
  accessToken: string,
  now: number = Date.now(),
): string {
  const ath = createHash("sha256").update(accessToken).digest("base64url");
  return signClientJwt("client-address+jwt", { client_address: address, ath }, config, now);
}
