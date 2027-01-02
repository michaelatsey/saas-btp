// What stands for the other hosts on one computer, written once for the screen tests (playwright.config.ts) and for the
// command that opens the application (preview.mjs): the ports, the key pair, and what the application and the stub of the
// API and the identity host (e2e/stub-api.mjs) are given. Never part of the application.
import { createPublicKey, generateKeyPairSync } from "node:crypto";
import { mkdtempSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

/** `web`: the address the browser opens. */
export const SCREEN_TEST_PORTS = { web: 3100, stub: 4010 };
/** Others, so that both run at once; 3200 is the field application's screen tests'. `app`: the application, behind `web`. */
export const PREVIEW_PORTS = { web: 3210, app: 3211, stub: 4020 };

/** The BFF's private key, made for one run: PKCS #8 PEM, ECDSA on P-256. */
export const newClientKey = () => String(generateKeyPairSync("ec", { namedCurve: "P-256" }).privateKey.export({ type: "pkcs8", format: "pem" }));

/** The path of a new session database (ADR-ARCH-064), in a directory of its own. @param {string} name */
export const newSessionsPath = (name) => join(mkdtempSync(join(tmpdir(), `${name}-`)), "sessions.db");

/**
 * The addresses, and the environment of the stub and of the application.
 * @param {{ ports: { web: number, stub: number }, privateKey: string, sessions: string }} run
 */
export function localHosts({ ports, privateKey, sessions }) {
  const stub = `http://127.0.0.1:${ports.stub}`;
  const web = `http://127.0.0.1:${ports.web}`;
  // The same stub as the identity host, by another name: `localhost` and `127.0.0.1` are two sites to
  // the browser, as the identity host and the web application may be, so the callback is a cross-site
  // navigation and the cookies' `SameSite` counts.
  const identity = `http://localhost:${ports.stub}`;
  return {
    stub,
    web,
    stubEnv: {
      STUB_PORT: String(ports.stub),
      IDENTITY_ORIGIN: identity,
      WEB_CLIENT_PUBLIC_KEY: String(createPublicKey(privateKey).export({ type: "spki", format: "pem" })),
      WEB_CLIENT_REDIRECT_URI: `${web}/bff/sign-in/callback`,
    },
    webEnv: {
      API_BASE_URL: stub,
      IDENTITY_BASE_URL: identity,
      SESSION_DATABASE_PATH: sessions,
      WEB_BASE_URL: web,
      IDENTITY_CLIENT_PRIVATE_KEY: privateKey,
      // The reverse proxy's address: the tests' own connections stand for it, and preview.mjs's proxy.
      WEB_KNOWN_PROXY: "127.0.0.1",
    },
  };
}
