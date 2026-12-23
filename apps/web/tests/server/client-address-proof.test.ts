import { createHash, createPublicKey, verify } from "node:crypto";
import { readFileSync, writeFileSync } from "node:fs";
import { fileURLToPath } from "node:url";

import { describe, expect, it } from "vitest";

import { clientAddressProof } from "../../src/server/bff/client-address-proof";
import { IDENTITY, keyPair, KEYS } from "../support/sign-in";

// The proof of a browser's address (ADR-ARCH-086 decision 1). The fixture is a proof this code made,
// with a key thrown away: the identity host's suite accepts it
// (apps/api/tests/SaasBtp.Identity.IntegrationTests/ClientAddressProofFixtureTests.cs), so a change on
// either side alone fails one of the two. Make it again with UPDATE_CLIENT_ADDRESS_PROOF=1.
const FIXTURE = fileURLToPath(new URL("../support/client-address-proof.json", import.meta.url));

type Fixture = { publicKey: string; identityBaseUrl: string; issuedAt: number; clientAddress: string; boundTo: string; protected: string; payload: string; signature: string };

const decode = (part: string) => JSON.parse(Buffer.from(part, "base64url").toString()) as Record<string, unknown>;

function signedBy(publicKey: string, [head, payload, signature]: string[]) {
  return verify("sha256", Buffer.from(`${head}.${payload}`), { key: createPublicKey(publicKey), dsaEncoding: "ieee-p1363" }, Buffer.from(signature, "base64url"));
}

if (process.env.UPDATE_CLIENT_ADDRESS_PROOF === "1") {
  const { privateKey, publicPem } = keyPair();
  const input = { publicKey: publicPem, identityBaseUrl: IDENTITY, issuedAt: 1_800_000_000, clientAddress: "2001:db8::23", boundTo: "fixture-bearer" };
  const [head, payload, signature] = clientAddressProof({ identityBaseUrl: IDENTITY, privateKey }, input.clientAddress, input.boundTo, input.issuedAt * 1000).split(".");
  writeFileSync(FIXTURE, `${JSON.stringify({ ...input, protected: head, payload, signature }, null, 2)}\n`);
}

describe("the proof of a browser's address", () => {
  const now = 1_700_000_000_900;
  const parts = clientAddressProof({ identityBaseUrl: IDENTITY, privateKey: KEYS.privateKey }, "198.51.100.23", "an-access-token", now).split(".");

  it("states the address for one access token and the identity host, for 60 seconds", () => {
    expect(parts).toHaveLength(3);
    expect(decode(parts[0])).toEqual({ alg: "ES256", typ: "client-address+jwt" });
    expect(decode(parts[1])).toEqual({
      iss: "saasbtp-web",
      aud: `${IDENTITY}/`,
      client_address: "198.51.100.23",
      ath: createHash("sha256").update("an-access-token").digest("base64url"),
      iat: 1_700_000_000,
      exp: 1_700_000_060,
    });
  });

  it("is signed with the BFF's key, in the JWS form of ES256", () => {
    expect(Buffer.from(parts[2], "base64url")).toHaveLength(64);
    expect(signedBy(KEYS.publicPem, parts)).toBe(true);
    expect(signedBy(keyPair().publicPem, parts)).toBe(false);
  });

  it("is still the one the identity host's suite accepts", () => {
    const fixture = JSON.parse(readFileSync(FIXTURE, "utf8")) as Fixture;
    const made = clientAddressProof({ identityBaseUrl: fixture.identityBaseUrl, privateKey: KEYS.privateKey }, fixture.clientAddress, fixture.boundTo, fixture.issuedAt * 1000);
    expect(made.split(".").slice(0, 2)).toEqual([fixture.protected, fixture.payload]);
    expect(signedBy(fixture.publicKey, [fixture.protected, fixture.payload, fixture.signature])).toBe(true);
  });
});
