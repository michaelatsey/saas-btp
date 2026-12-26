import { readMeans, readOperator } from "@saas-btp/identity-client";

import { createClients } from "@/clients";

const API = "https://api.example.test";
const TOKEN = "identity-token";

/** The application's identity client for one configured address: what it sends, and how often it asks for a token. */
function identityClient(identityBaseUrl: string, identityToken: jest.Mock<Promise<string>> = jest.fn(async () => TOKEN)) {
  const sent: { url: string; authorization: string | null }[] = [];
  const send = (async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = new Request(input, init);
    sent.push({ url: request.url, authorization: request.headers.get("authorization") });
    return new Response("{}", { status: 200, headers: { "content-type": "application/json" } });
  }) as typeof fetch;
  return { client: createClients({ apiBaseUrl: API, identityBaseUrl }, send, identityToken).identity, sent, identityToken };
}

describe.each([
  ["an origin alone", "https://identity.example.test", "https://identity.example.test"],
  ["an origin and a slash", "https://identity.example.test/", "https://identity.example.test"],
  ["a path", "https://identity.example.test/auth/host", "https://identity.example.test/auth/host"],
  ["a path and a slash", "https://identity.example.test/auth/host/", "https://identity.example.test/auth/host"],
])("the identity client of %s", (_name, configured, base) => {
  it("gives a person request the token", async () => {
    const { client, sent } = identityClient(configured);
    await readMeans({ client });
    expect(sent).toEqual([{ url: `${base}/api/v1/me/means`, authorization: `Bearer ${TOKEN}` }]);
  });

  it("sends no person request when the token is refused, as it is offline", async () => {
    const { client, sent } = identityClient(configured, jest.fn(() => Promise.reject(new Error("No connection"))));
    expect((await readMeans({ client })).error).toBeDefined();
    expect(sent).toEqual([]);
  });

  it("gives a public request no token, and asks for none", async () => {
    const { client, sent, identityToken } = identityClient(configured);
    await readOperator({ client });
    expect(sent).toEqual([{ url: `${base}/api/v1/operator`, authorization: null }]);
    expect(identityToken).not.toHaveBeenCalled();
  });

  it.each([
    ["another host", "https://other.example.test"],
    ["another port", "https://identity.example.test:8443"],
    ["another scheme", "http://identity.example.test"],
    ["a host that starts with the configured one", "https://identity.example.test.evil.test"],
    ["the configured host as a user name", "https://identity.example.test@evil.test"],
  ])("sends nothing to %s, and asks for no token", async (_other, origin) => {
    const { client, sent, identityToken } = identityClient(configured);
    const baseUrl = `${origin}${new URL(base).pathname.replace(/\/$/, "")}`;
    expect((await readMeans({ client, baseUrl })).error).toBeDefined();
    expect((await readOperator({ client, baseUrl })).error).toBeDefined();
    expect(sent).toEqual([]);
    expect(identityToken).not.toHaveBeenCalled();
  });

  it.each(["..", "%2e%2e", "%2E.", ".%2e"])("reads a path with %s as the host does: a public request carries no token", async (up) => {
    const { client, sent, identityToken } = identityClient(configured);
    await client.get({ url: `/api/v1/me/${up}/operator` });
    expect(sent).toEqual([{ url: `${base}/api/v1/operator`, authorization: null }]);
    expect(identityToken).not.toHaveBeenCalled();
  });

  it.each(["..%2f", "%2e%2e%2F", "..%5c", "%2e%2e%5C"])("refuses a path that hides its way up in %s", async (up) => {
    const { client, sent, identityToken } = identityClient(configured);
    expect((await client.get({ url: `/api/v1/me/${up}operator` })).error).toBeDefined();
    expect(sent).toEqual([]);
    expect(identityToken).not.toHaveBeenCalled();
  });
});

describe("the identity client of an address with a path", () => {
  const base = "https://identity.example.test/auth/host";

  it.each([
    ["without the path", { baseUrl: "https://identity.example.test", url: "/api/v1/me/means" }],
    ["with a path that starts with it", { baseUrl: `${base}s`, url: "/api/v1/me/means" }],
    ["that leaves it by ..", { url: "/../../api/v1/me/means" }],
    ["that leaves it by %2e%2e", { url: "/%2e%2e/%2e%2e/api/v1/me/means" }],
  ])("sends nothing to an address %s", async (_name, options) => {
    const { client, sent, identityToken } = identityClient(base);
    expect((await client.get(options)).error).toBeDefined();
    expect(sent).toEqual([]);
    expect(identityToken).not.toHaveBeenCalled();
  });
});
