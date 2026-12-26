import { readRuntimeConfig } from "@/config/runtime-config";

describe("readRuntimeConfig", () => {
  it("reads both addresses from the build's extra", () => {
    expect(readRuntimeConfig({ apiBaseUrl: "https://api.example.test/", identityBaseUrl: "http://127.0.0.1:5081" })).toEqual({
      apiBaseUrl: "https://api.example.test",
      identityBaseUrl: "http://127.0.0.1:5081",
    });
  });

  it("reads the sign-in's return when the build has one, and refuses one that is not https", () => {
    const addresses = { apiBaseUrl: "https://api.example.test", identityBaseUrl: "https://id.example.test" };
    const signInReturnUrl = "https://app.example.test/field/sign-in/return";
    expect(readRuntimeConfig({ ...addresses, signInReturnUrl }).signInReturnUrl).toBe(signInReturnUrl);
    for (const value of ["http://app.example.test/field/sign-in/return", "placeholder-pass", 1]) {
      expect(() => readRuntimeConfig({ ...addresses, signInReturnUrl: value })).toThrow(/WEB_BASE_URL \(extra.signInReturnUrl\)/);
      expect(() => readRuntimeConfig({ ...addresses, signInReturnUrl: value })).not.toThrow(/placeholder-pass/);
    }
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
