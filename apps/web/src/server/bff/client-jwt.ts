import "server-only";

import { sign } from "node:crypto";

import type { SignInConfig } from "../config";

export const CLIENT_ID = "saasbtp-web";

const LIFETIME_S = 60;

/**
 * A JWT the BFF signs for the identity host with `saasbtp-web`'s key, ES256, for 60 seconds. `type` tells
 * what it is for: the host accepts none in the place of another.
 */
export function signClientJwt(type: string, claims: object, config: Pick<SignInConfig, "identityBaseUrl" | "privateKey">, now: number): string {
  const issuedAt = Math.floor(now / 1000);
  const encode = (value: object) => Buffer.from(JSON.stringify(value)).toString("base64url");
  // The audience is the identity host's issuer: its origin with a trailing slash.
  const payload = { iss: CLIENT_ID, aud: `${config.identityBaseUrl}/`, ...claims, iat: issuedAt, exp: issuedAt + LIFETIME_S };
  const content = `${encode({ alg: "ES256", typ: type })}.${encode(payload)}`;
  const signature = sign("sha256", Buffer.from(content), { key: config.privateKey, dsaEncoding: "ieee-p1363" });
  return `${content}.${signature.toString("base64url")}`;
}
