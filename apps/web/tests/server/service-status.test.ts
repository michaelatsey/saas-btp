import { describe, expect, it } from "vitest";

import { readApiStatus } from "../../src/server/data/service-status";
import { createServerClients } from "../../src/server/clients";

const config = { apiBaseUrl: "https://api.example.test", identityBaseUrl: "https://id.example.test" };

function clientAnswering(answer: (url: string, signal?: AbortSignal | null) => Promise<Response>) {
  const calls: string[] = [];
  const fetchImpl = (async (input: RequestInfo | URL, init?: RequestInit) => {
    const request = input instanceof Request ? input : new Request(input, init);
    calls.push(request.url);
    return answer(request.url, request.signal);
  }) as typeof fetch;
  return { client: createServerClients(config, fetchImpl).api, calls };
}

describe("the API's availability, read on the server", () => {
  it("is available when GET /api/v1/ping answers 200 at the configured base URL", async () => {
    const { client, calls } = clientAnswering(async () => Response.json({ status: "ok" }));
    await expect(readApiStatus(client)).resolves.toBe("available");
    expect(calls).toEqual(["https://api.example.test/api/v1/ping"]);
  });

  it("is unavailable when a 200 is not the API's JSON answer (a proxy's HTML page)", async () => {
    const { client } = clientAnswering(async () => new Response("<html>maintenance</html>", { status: 200, headers: { "content-type": "application/json" } }));
    await expect(readApiStatus(client)).resolves.toBe("unavailable");
  });

  it("is unavailable when the API answers 200 with another body than its ping's", async () => {
    const { client } = clientAnswering(async () => Response.json({ hello: "world" }));
    await expect(readApiStatus(client)).resolves.toBe("unavailable");
  });

  it("is unavailable when the API answers an error", async () => {
    const { client } = clientAnswering(async () => new Response(null, { status: 503 }));
    await expect(readApiStatus(client)).resolves.toBe("unavailable");
  });

  it("is unavailable when the API cannot be reached", async () => {
    const { client } = clientAnswering(async () => {
      throw new TypeError("fetch failed");
    });
    await expect(readApiStatus(client)).resolves.toBe("unavailable");
  });

  it("is unavailable when the API does not answer in time", async () => {
    const { client } = clientAnswering(
      (_url, signal) =>
        new Promise((_resolve, reject) => {
          signal?.addEventListener("abort", () => reject(signal.reason));
        }),
    );
    await expect(readApiStatus(client, 50)).resolves.toBe("unavailable");
  });
});
