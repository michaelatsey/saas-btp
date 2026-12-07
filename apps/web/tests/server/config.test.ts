import { describe, expect, it } from "vitest";

import { readServerConfig, ServerConfigError } from "../../src/server/config";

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
