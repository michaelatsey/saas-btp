import { describe, expect, it } from "vitest";

import { readServerConfig, ServerConfigError } from "../../src/server/config";

const valid = { API_BASE_URL: "https://api.example.test", IDENTITY_BASE_URL: "https://id.example.test" };

describe("the server's configuration", () => {
  it("reads both base URLs from the environment", () => {
    expect(readServerConfig(valid)).toEqual({
      apiBaseUrl: "https://api.example.test",
      identityBaseUrl: "https://id.example.test",
    });
  });

  it("accepts http, for local hosts", () => {
    expect(readServerConfig({ API_BASE_URL: "http://127.0.0.1:5080", IDENTITY_BASE_URL: "http://127.0.0.1:5081" }).apiBaseUrl).toBe(
      "http://127.0.0.1:5080",
    );
  });

  it.each([
    ["API_BASE_URL", { IDENTITY_BASE_URL: valid.IDENTITY_BASE_URL }],
    ["IDENTITY_BASE_URL", { API_BASE_URL: valid.API_BASE_URL }],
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
});
