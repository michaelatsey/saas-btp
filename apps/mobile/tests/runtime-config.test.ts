import { readRuntimeConfig } from "@/config/runtime-config";

describe("readRuntimeConfig", () => {
  it("reads both addresses from the build's extra", () => {
    expect(readRuntimeConfig({ apiBaseUrl: "https://api.example.test/", identityBaseUrl: "http://127.0.0.1:5081" })).toEqual({
      apiBaseUrl: "https://api.example.test",
      identityBaseUrl: "http://127.0.0.1:5081",
    });
  });

  it("refuses a missing or invalid address, naming its variable", () => {
    expect(() => readRuntimeConfig({ identityBaseUrl: "https://id.example.test" })).toThrow(/API_BASE_URL \(extra.apiBaseUrl\).*not set/);
    expect(() => readRuntimeConfig({ apiBaseUrl: "https://api.example.test", identityBaseUrl: "file:///x" })).toThrow(/IDENTITY_BASE_URL/);
    expect(() => readRuntimeConfig(undefined)).toThrow(/API_BASE_URL/);
    expect(() => readRuntimeConfig({ apiBaseUrl: "https://u:p@api.example.test", identityBaseUrl: "https://id.example.test" })).toThrow(
      /API_BASE_URL \(extra.apiBaseUrl\) must not carry a user name, a password, a query string or a fragment/,
    );
    for (const carrier of ["https://id.example.test/?k=placeholder-pass", "https://id.example.test/#placeholder-pass"]) {
      expect(() => readRuntimeConfig({ apiBaseUrl: "https://api.example.test", identityBaseUrl: carrier })).toThrow(
        /IDENTITY_BASE_URL \(extra.identityBaseUrl\) must not carry/,
      );
    }
    expect(() => readRuntimeConfig({ apiBaseUrl: "placeholder-pass", identityBaseUrl: "https://id.example.test" })).not.toThrow(/placeholder-pass/);
  });
});
