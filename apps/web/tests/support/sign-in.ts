import { generateKeyPairSync } from "node:crypto";

import { createFakeIdentityHost } from "./fake-identity-host.mjs";

// What the web sign-in's unit tests share: the origins, a key pair made for the run, and the fake
// identity host that holds its public half.
export const WEB = "https://web.example.test";
export const IDENTITY = "https://id.example.test";
export const API = "https://api.example.test";
export const REDIRECT_URI = `${WEB}/bff/sign-in/callback`;

export function keyPair(namedCurve = "P-256") {
  const { privateKey, publicKey } = generateKeyPairSync("ec", { namedCurve });
  return {
    privateKey,
    privatePem: privateKey.export({ type: "pkcs8", format: "pem" }) as string,
    publicPem: publicKey.export({ type: "spki", format: "pem" }) as string,
  };
}

export const KEYS = keyPair();

export function fakeHost(options: { now?: () => number; leewayMs?: number } = {}) {
  return createFakeIdentityHost({ origin: IDENTITY, publicKey: KEYS.publicPem, redirectUri: REDIRECT_URI, ...options });
}

/** A `Set-Cookie` line: its name, its value and its attributes by lower-case name. */
export function parseSetCookie(line: string) {
  const [pair, ...rest] = line.split(";").map((part) => part.trim());
  const separator = pair.indexOf("=");
  const attributes = new Map(
    rest.map((attribute): [string, string] => {
      const eq = attribute.indexOf("=");
      return eq === -1 ? [attribute.toLowerCase(), ""] : [attribute.slice(0, eq).toLowerCase(), attribute.slice(eq + 1)];
    }),
  );
  return { name: pair.slice(0, separator), value: pair.slice(separator + 1), attributes };
}
