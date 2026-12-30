import { generateKeyPairSync } from "node:crypto";

import { describe, expect, it } from "vitest";

import { readFoundingPageOpen, readServerConfig, readSignInConfig, ServerConfigError } from "../../src/server/config";
import { keyPair, KEYS } from "../support/sign-in";

const valid = {
  API_BASE_URL: "https://api.example.test",
  IDENTITY_BASE_URL: "https://id.example.test",
  SESSION_DATABASE_PATH: "/var/lib/saas-btp-web/sessions.db",
};

describe("the server's configuration", () => {
  it("reads both base URLs and the session database's path from the environment", () => {
    expect(readServerConfig(valid)).toEqual({
      apiBaseUrl: "https://api.example.test",
      identityBaseUrl: "https://id.example.test",
      sessionDatabasePath: "/var/lib/saas-btp-web/sessions.db",
    });
  });

  it("accepts http, for local hosts", () => {
    expect(readServerConfig({ ...valid, API_BASE_URL: "http://127.0.0.1:5080", IDENTITY_BASE_URL: "http://127.0.0.1:5081" }).apiBaseUrl).toBe(
      "http://127.0.0.1:5080",
    );
  });

  it.each([
    ["API_BASE_URL", { ...valid, API_BASE_URL: undefined }],
    ["IDENTITY_BASE_URL", { ...valid, IDENTITY_BASE_URL: undefined }],
    ["SESSION_DATABASE_PATH", { ...valid, SESSION_DATABASE_PATH: undefined }],
  ])("refuses a missing %s, naming it", (name, env) => {
    expect(() => readServerConfig(env)).toThrow(ServerConfigError);
    expect(() => readServerConfig(env)).toThrow(name);
  });

  it.each(["/api", "api.example.test", "ftp://api.example.test", ""])("refuses %j as a base URL", (value) => {
    expect(() => readServerConfig({ ...valid, API_BASE_URL: value })).toThrow("API_BASE_URL");
  });

  it("drops a trailing slash, since the generated paths start with one", () => {
    expect(readServerConfig({ ...valid, API_BASE_URL: "https://api.example.test/" }).apiBaseUrl).toBe("https://api.example.test");
  });

  // The BFF forwards to `<base>/api/v1/...` and checks the destination's origin and path
  // (src/server/bff/forward.ts): a base URL carrying a path, a query, a fragment or credentials would
  // move `/api/v1` away from the host's own, so it is refused.
  it.each([
    "https://id.example.test/prefix",
    "https://id.example.test/api/v1",
    "https://id.example.test/?a=b",
    "https://id.example.test/#top",
    "https://user:secret@id.example.test",
  ])("refuses %j as a base URL, since the BFF's destination would leave the host's /api/v1", (value) => {
    expect(() => readServerConfig({ ...valid, IDENTITY_BASE_URL: value })).toThrow("IDENTITY_BASE_URL");
  });

  it.each(["sessions.db", "./data/sessions.db", ""])("refuses %j as the session database's path, which must be absolute", (value) => {
    expect(() => readServerConfig({ ...valid, SESSION_DATABASE_PATH: value })).toThrow("SESSION_DATABASE_PATH");
  });
});

// Read when a person signs in or a session is refreshed, not at start: a server without them still
// serves (the container image's check starts it so).
describe("the sign-in's configuration", () => {
  const signIn = { ...valid, WEB_BASE_URL: "https://web.example.test/", IDENTITY_CLIENT_PRIVATE_KEY: KEYS.privatePem };

  it("reads the origins and the private key, and derives the one redirect URI", () => {
    const config = readSignInConfig(signIn);
    expect(config).toMatchObject({
      webBaseUrl: "https://web.example.test",
      redirectUri: "https://web.example.test/bff/sign-in/callback",
      identityBaseUrl: "https://id.example.test",
    });
    expect(config.privateKey.equals(KEYS.privateKey)).toBe(true);
  });

  it("is not needed by the server's own", () => {
    expect(() => readServerConfig(valid)).not.toThrow();
  });

  it("accepts the key as `openssl ecparam -genkey` writes it", () => {
    const sec1 = KEYS.privateKey.export({ type: "sec1", format: "pem" }) as string;
    expect(readSignInConfig({ ...signIn, IDENTITY_CLIENT_PRIVATE_KEY: sec1 }).privateKey.equals(KEYS.privateKey)).toBe(true);
  });

  it.each(["WEB_BASE_URL", "IDENTITY_BASE_URL", "IDENTITY_CLIENT_PRIVATE_KEY"])("refuses a missing %s, naming it", (name) => {
    expect(() => readSignInConfig({ ...signIn, [name]: undefined })).toThrow(ServerConfigError);
    expect(() => readSignInConfig({ ...signIn, [name]: undefined })).toThrow(name);
  });

  const pem = KEYS.privatePem;
  it.each([
    ["not PEM", "a-secret-that-is-not-pem"],
    ["cut short", pem.slice(0, 80)],
    ["corrupt", pem.replace(/\n.{20}/, "\nAAAAAAAAAAAAAAAAAAAA")],
    ["two blocks", pem + pem],
    ["text around the block", `secret-prefix ${pem}`],
    ["a public key", KEYS.publicPem],
    ["another curve", keyPair("P-384").privatePem],
    ["an RSA key", generateKeyPairSync("rsa", { modulusLength: 2048 }).privateKey.export({ type: "pkcs8", format: "pem" }) as string],
  ])("refuses a private key that is %s, naming the setting and never showing the value", (_, value) => {
    let error: unknown;
    try {
      readSignInConfig({ ...signIn, IDENTITY_CLIENT_PRIVATE_KEY: value });
    } catch (thrown) {
      error = thrown;
    }
    expect(error).toBeInstanceOf(ServerConfigError);
    const { message, stack, cause } = error as Error;
    expect(message).toContain("IDENTITY_CLIENT_PRIVATE_KEY");
    expect(cause).toBeUndefined();
    for (const line of value.split("\n").filter((part) => part && !part.startsWith("-----"))) expect(`${message}${stack}`).not.toContain(line);
  });
});

describe("whether the founding page is open", () => {
  it("is open for `true` alone", () => expect(readFoundingPageOpen({ FOUNDING_PAGE_OPEN: "true" })).toBe(true));

  it.each([undefined, "", "false", "TRUE", "1", " true", "yes"])("is closed for %j", (value) => {
    expect(readFoundingPageOpen({ FOUNDING_PAGE_OPEN: value })).toBe(false);
  });
});
