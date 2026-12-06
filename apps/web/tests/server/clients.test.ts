import { describe, expect, it } from "vitest";

import { createServerClients } from "../../src/server/clients";

describe("the server's clients", () => {
  it("gives each generated client its own configured base URL", () => {
    const clients = createServerClients({ apiBaseUrl: "https://api.example.test", identityBaseUrl: "https://id.example.test" });
    expect(clients.api.getConfig().baseUrl).toBe("https://api.example.test");
    expect(clients.identity.getConfig().baseUrl).toBe("https://id.example.test");
  });
});
