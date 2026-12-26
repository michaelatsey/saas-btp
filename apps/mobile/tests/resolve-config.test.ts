import { DEVELOPMENT_DEFAULTS, resolveAppConfig } from "../config/resolve";

describe("resolveAppConfig", () => {
  it("resolves an empty environment to the development variant and its defaults", () => {
    // What a production-mode command gives (expo export, an EAS build of the development profile):
    // no dotenv file loaded, no variable set.
    expect(resolveAppConfig({})).toEqual({
      variant: "development",
      androidPackage: "com.atseandco.rocelis.dev",
      apiBaseUrl: DEVELOPMENT_DEFAULTS.API_BASE_URL,
      identityBaseUrl: DEVELOPMENT_DEFAULTS.IDENTITY_BASE_URL,
    });
    expect(DEVELOPMENT_DEFAULTS).toEqual({ API_BASE_URL: "http://127.0.0.1:5080", IDENTITY_BASE_URL: "http://127.0.0.1:5081" });
  });

  it("takes the development addresses from the environment when they are set", () => {
    const resolved = resolveAppConfig({ API_BASE_URL: "http://192.168.1.20:5080/", IDENTITY_BASE_URL: "http://192.168.1.20:5081" });
    expect(resolved.apiBaseUrl).toBe("http://192.168.1.20:5080");
    expect(resolved.identityBaseUrl).toBe("http://192.168.1.20:5081");
  });

  it("refuses a set address that is not http or https", () => {
    expect(() => resolveAppConfig({ API_BASE_URL: "ftp://host" })).toThrow(/API_BASE_URL must be an http or https URL/);
    expect(() => resolveAppConfig({ IDENTITY_BASE_URL: "nope" })).toThrow(/IDENTITY_BASE_URL must be an absolute URL/);
  });

  it("refuses an unknown variant", () => {
    expect(() => resolveAppConfig({ APP_VARIANT: "production" })).toThrow(/APP_VARIANT must be one of development, staging/);
  });

  const staging = {
    APP_VARIANT: "staging",
    API_BASE_URL: "https://api.staging.example.test",
    IDENTITY_BASE_URL: "https://identity.staging.example.test",
    WEB_BASE_URL: "https://app.staging.example.test",
    EAS_PROJECT_ID: "00000000-0000-4000-8000-000000000000",
  };

  it("refuses a staging build without its addresses or its project ID", () => {
    expect(() => resolveAppConfig({ ...staging, API_BASE_URL: undefined })).toThrow(/API_BASE_URL must be set for the staging variant/);
    expect(() => resolveAppConfig({ ...staging, IDENTITY_BASE_URL: "" })).toThrow(/IDENTITY_BASE_URL must be set for the staging variant/);
    expect(() => resolveAppConfig({ ...staging, WEB_BASE_URL: "" })).toThrow(/WEB_BASE_URL must be set for the staging variant/);
    expect(() => resolveAppConfig({ ...staging, EAS_PROJECT_ID: undefined })).toThrow(/EAS_PROJECT_ID must be set/);
  });

  it("refuses a cleartext staging address", () => {
    expect(() => resolveAppConfig({ ...staging, API_BASE_URL: "http://api.staging.example.test" })).toThrow(
      /API_BASE_URL must be an https URL for the staging variant/,
    );
    expect(() => resolveAppConfig({ ...staging, IDENTITY_BASE_URL: "http://identity.staging.example.test" })).toThrow(
      /IDENTITY_BASE_URL must be an https URL for the staging variant/,
    );
  });

  it("refuses an address that carries a user name, a password, a query string or a fragment, without echoing it", () => {
    const carriers = [
      "https://placeholder-user:placeholder-pass@HOST",
      "https://placeholder-user@HOST",
      "https://HOST/?token=placeholder-pass",
      "https://HOST/#placeholder-pass",
      "https://HOST/?",
      "https://HOST/#",
    ];
    for (const name of ["API_BASE_URL", "IDENTITY_BASE_URL"] as const) {
      for (const carrier of carriers) {
        const value = carrier.replace("HOST", `${name.toLowerCase()}.staging.example.test`);
        const refusal = new RegExp(`${name} must not carry a user name, a password, a query string or a fragment`);
        expect(() => resolveAppConfig({ ...staging, [name]: value })).toThrow(refusal);
        expect(() => resolveAppConfig({ ...staging, [name]: value })).not.toThrow(/placeholder-/);
        expect(() => resolveAppConfig({ [name]: value.replace("https", "http") })).toThrow(refusal);
      }
    }
  });

  it("never echoes a refused address", () => {
    expect(() => resolveAppConfig({ API_BASE_URL: "ftp://placeholder-pass.example.test" })).not.toThrow(/placeholder-pass/);
    expect(() => resolveAppConfig({ IDENTITY_BASE_URL: "placeholder-pass" })).not.toThrow(/placeholder-pass/);
    expect(() => resolveAppConfig({ ...staging, API_BASE_URL: "http://placeholder-pass.example.test" })).not.toThrow(/placeholder-pass/);
  });

  const development = { IDENTITY_BASE_URL: "https://identity.example.test", WEB_BASE_URL: "https://app.example.test/" };

  it("gives a development build a sign-in return only when WEB_BASE_URL is set", () => {
    expect(resolveAppConfig({})).not.toHaveProperty("signInReturnUrl");
    expect(resolveAppConfig(development).signInReturnUrl).toBe("https://app.example.test/field/sign-in/return");
  });

  it("refuses, in every variant, a WEB_BASE_URL that is not an https origin alone, without echoing it", () => {
    for (const env of [staging, development]) {
      for (const value of [
        "http://placeholder-app.example.test",
        "placeholder-app",
        "https://placeholder-app.example.test:8443",
        "https://placeholder-app.example.test/path",
        "https://user:placeholder-pass@app.example.test",
        "https://placeholder-app.example.test/?a=b",
        "https://placeholder-app.example.test/#a",
      ]) {
        expect(() => resolveAppConfig({ ...env, WEB_BASE_URL: value })).toThrow(/WEB_BASE_URL must/);
        expect(() => resolveAppConfig({ ...env, WEB_BASE_URL: value })).not.toThrow(/placeholder-/);
      }
    }
  });

  it("refuses a WEB_BASE_URL on the identity host's name", () => {
    for (const env of [staging, development]) {
      expect(() => resolveAppConfig({ ...env, WEB_BASE_URL: env.IDENTITY_BASE_URL })).toThrow(/WEB_BASE_URL must be on another hostname than IDENTITY_BASE_URL/);
    }
  });

  it("refuses a sign-in over a cleartext identity host", () => {
    const refusal = /IDENTITY_BASE_URL must be an https URL when WEB_BASE_URL is set/;
    expect(() => resolveAppConfig({ WEB_BASE_URL: development.WEB_BASE_URL })).toThrow(refusal);
    expect(() => resolveAppConfig({ ...development, IDENTITY_BASE_URL: "http://192.168.1.20:5081" })).toThrow(refusal);
  });

  it("resolves a staging build with its https addresses and project ID", () => {
    expect(resolveAppConfig(staging)).toEqual({
      variant: "staging",
      androidPackage: "com.atseandco.rocelis.staging",
      apiBaseUrl: "https://api.staging.example.test",
      identityBaseUrl: "https://identity.staging.example.test",
      signInReturnUrl: "https://app.staging.example.test/field/sign-in/return",
      easProjectId: staging.EAS_PROJECT_ID,
    });
  });
});
