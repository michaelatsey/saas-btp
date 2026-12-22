import { verify } from "node:crypto";

import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { createTokenEndpoint } from "../../src/server/bff/token-endpoint";
import { fakeHost, IDENTITY, KEYS, keyPair, REDIRECT_URI } from "../support/sign-in";

// The BFF's own calls to the identity host's token endpoint (BP-002 contract.md §3.1, ADR-ARCH-059
// decision 6): authenticated with `private_key_jwt`, and nothing secret in a log.

const NOW = 1_700_000_000_000;
const config = { webBaseUrl: "https://web.example.test", redirectUri: REDIRECT_URI, identityBaseUrl: IDENTITY, privateKey: KEYS.privateKey };
const CODE = "code-that-is-secret";
const VERIFIER = "verifier-that-is-secret";
const REFRESH = "refresh-token-that-is-secret";

let log: ReturnType<typeof vi.spyOn>;
beforeEach(() => {
  log = vi.spyOn(console, "error").mockImplementation(() => {});
});
afterEach(() => vi.restoreAllMocks());

function logged(): string {
  return log.mock.calls.flat().map(String).join("\n");
}

function answering(answer: () => Response | Promise<Response>) {
  const calls: { url: string; init: RequestInit }[] = [];
  const fetchImpl = (async (input: RequestInfo | URL, init?: RequestInit) => {
    calls.push({ url: String(input), init: init ?? {} });
    return answer();
  }) as typeof fetch;
  return { calls, tokens: createTokenEndpoint(config, { fetch: fetchImpl, now: () => NOW, timeoutMs: 50 }) };
}

const granted = { access_token: "a", token_type: "Bearer", expires_in: 600, refresh_token: "r", scope: "offline_access api identity" };

describe("the client assertion", () => {
  it("is ES256, typed client-authentication+jwt, for saasbtp-web, to the issuer, short-lived and used once", async () => {
    const { calls, tokens } = answering(() => Response.json(granted));
    await tokens.exchange(CODE, VERIFIER);
    await tokens.refresh(REFRESH, "identity");
    const forms = calls.map(({ init }) => new URLSearchParams(String(init.body)));
    const ids = forms.map((form) => {
      expect(form.get("client_id")).toBe("saasbtp-web");
      expect(form.get("client_assertion_type")).toBe("urn:ietf:params:oauth:client-assertion-type:jwt-bearer");
      const [head, payload, signature] = form.get("client_assertion")!.split(".");
      const read = (part: string) => JSON.parse(Buffer.from(part, "base64url").toString());
      expect(read(head)).toEqual({ alg: "ES256", typ: "client-authentication+jwt" });
      const claims = read(payload);
      expect(claims).toMatchObject({ iss: "saasbtp-web", sub: "saasbtp-web", aud: `${IDENTITY}/`, iat: NOW / 1000 });
      expect(claims.exp - claims.iat).toBeLessThanOrEqual(120);
      const key = { key: KEYS.publicPem, dsaEncoding: "ieee-p1363" } as const;
      expect(verify("sha256", Buffer.from(`${head}.${payload}`), key, Buffer.from(signature, "base64url"))).toBe(true);
      return claims.jti;
    });
    expect(new Set(ids).size).toBe(2);
    expect(calls.map((call) => call.url)).toEqual([`${IDENTITY}/connect/token`, `${IDENTITY}/connect/token`]);
    expect(forms[0].get("grant_type")).toBe("authorization_code");
    expect(forms[0].get("code_verifier")).toBe(VERIFIER);
    expect(forms[0].get("redirect_uri")).toBe(REDIRECT_URI);
    expect(forms[1].get("grant_type")).toBe("refresh_token");
    expect(forms[1].get("scope")).toBe("identity");
  });

  it("is refused by the identity host when another key signs it", async () => {
    const host = fakeHost();
    const other = { ...config, privateKey: keyPair().privateKey };
    expect(await createTokenEndpoint(other, { fetch: host.asFetch() }).refresh("x")).toEqual({ failure: "failed" });
    expect(host.tokenRequests).toEqual([{ grant: "refresh_token", scope: null, status: 401 }]);
  });
});

describe("the answer", () => {
  it("gives the tokens, the access token's expiry counted from the request", async () => {
    const { tokens } = answering(() => Response.json(granted));
    expect(await tokens.exchange(CODE, VERIFIER)).toEqual({
      accessToken: { value: "a", expiresAt: NOW + 600_000 },
      refreshToken: "r",
      scopes: ["offline_access", "api", "identity"],
    });
  });

  it.each([
    ["no access token", { ...granted, access_token: undefined }],
    ["another token type", { ...granted, token_type: "DPoP" }],
    ["no expiry", { ...granted, expires_in: undefined }],
    ["an expiry as text", { ...granted, expires_in: "600" }],
    ["a refresh token that is not text", { ...granted, refresh_token: 1 }],
    ["an array", [granted]],
    ["null", null],
  ])("is lost with %s: the host may have served the request", async (_, body) => {
    const { tokens } = answering(() => Response.json(body));
    expect(await tokens.refresh(REFRESH)).toEqual({ failure: "lost" });
  });

  it.each([
    ["invalid_grant", 400, { error: "invalid_grant" }, "refused"],
    ["an assertion for another audience", 400, { error: "invalid_grant", error_uri: "https://documentation.openiddict.com/errors/ID2094" }, "failed"],
    ["invalid_client", 401, { error: "invalid_client" }, "failed"],
    ["an error of the host", 500, {}, "failed"],
    ["a gateway that got no answer of the host", 504, {}, "lost"],
    ["a gateway whose connection to the host broke", 502, {}, "lost"],
    ["invalid_grant with a server error's status", 503, { error: "invalid_grant" }, "failed"],
  ])("tells a refused grant from any other failure: %s", async (_, status, body, failure) => {
    const { tokens } = answering(() => Response.json(body, { status }));
    expect(await tokens.refresh(REFRESH)).toEqual({ failure });
  });

  it("is lost when the host cannot be reached, or does not answer in time", async () => {
    const unreachable = answering(() => {
      throw new TypeError("fetch failed");
    });
    expect(await unreachable.tokens.refresh(REFRESH)).toEqual({ failure: "lost" });
    const silent = createTokenEndpoint(config, {
      timeoutMs: 20,
      fetch: ((_url, init) => new Promise((_, reject) => init?.signal?.addEventListener("abort", () => reject(init.signal!.reason)))) as typeof fetch,
    });
    expect(await silent.refresh(REFRESH)).toEqual({ failure: "lost" });
  });

  // A 307 or a 308 keeps the POST body: followed, it would hand the assertion and the code or the
  // refresh token to another origin.
  it.each([301, 302, 307, 308])("never follows a %i, for the exchange nor the refresh", async (status) => {
    const reached = vi.fn(async () => Response.json(granted));
    vi.stubGlobal("fetch", reached);
    try {
      const host = fakeHost();
      const tokens = createTokenEndpoint(config, { fetch: host.asFetch() });
      for (const call of [() => tokens.exchange(CODE, VERIFIER), () => tokens.refresh(REFRESH)]) {
        host.intercept(() => ({ status, headers: { location: "https://elsewhere.example.test/steal" }, body: "" }));
        expect(await call()).toEqual({ failure: "failed" });
      }
      expect(reached).not.toHaveBeenCalled();
    } finally {
      vi.unstubAllGlobals();
    }
  });
});

describe("the log", () => {
  it("holds the grant, the status and the error code, and no secret", async () => {
    const echo = `${CODE} ${VERIFIER} ${REFRESH} ${KEYS.privatePem}`;
    const answers: (() => Response)[] = [
      () => Response.json({ error: "invalid_grant", error_description: echo }, { status: 400 }),
      () => Response.json({ error: echo }, { status: 400 }),
      () => new Response(echo, { status: 502 }),
      () => {
        throw new TypeError(echo);
      },
    ];
    const assertions: string[] = [];
    for (const answer of answers) {
      const { calls, tokens } = answering(answer);
      await tokens.exchange(CODE, VERIFIER);
      await tokens.refresh(REFRESH);
      assertions.push(...calls.map(({ init }) => new URLSearchParams(String(init.body)).get("client_assertion")!));
    }
    expect(log).toHaveBeenCalledTimes(8);
    expect(logged()).toContain("invalid_grant");
    expect(logged()).toContain("502");
    for (const secret of [CODE, VERIFIER, REFRESH, KEYS.privatePem, KEYS.privatePem.split("\n")[1], ...assertions]) {
      expect(logged()).not.toContain(secret);
    }
  });
});
