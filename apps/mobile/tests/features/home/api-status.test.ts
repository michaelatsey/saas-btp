import { createClients } from "@/clients";
import { readApiStatus } from "@/features/home/api-status";

const config = { apiBaseUrl: "http://api.test", identityBaseUrl: "http://identity.test" };

function clientWith(fetchImpl: typeof fetch) {
  return createClients(config, fetchImpl).api;
}

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { "Content-Type": "application/json" } });

describe("readApiStatus, through the generated client", () => {
  it("is available on a 2xx with { status: ok }, calling GET /api/v1/ping", async () => {
    const fetchImpl = jest.fn(async (_req: Request) => json({ status: "ok" }));
    expect(await readApiStatus(clientWith(fetchImpl as unknown as typeof fetch))).toBe("available");
    const request = fetchImpl.mock.calls[0][0];
    expect(request.method).toBe("GET");
    expect(request.url).toBe("http://api.test/api/v1/ping");
  });

  it("is unavailable on an error status", async () => {
    expect(await readApiStatus(clientWith((async () => json({ status: "ok" }, 503)) as typeof fetch))).toBe("unavailable");
  });

  it("is unavailable on a body that is not its answer", async () => {
    expect(await readApiStatus(clientWith((async () => json({ status: "down" })) as typeof fetch))).toBe("unavailable");
    const html = async () => new Response("<html>proxy</html>", { status: 200, headers: { "Content-Type": "text/html" } });
    expect(await readApiStatus(clientWith(html as typeof fetch))).toBe("unavailable");
  });

  it("is unavailable on a network failure", async () => {
    expect(await readApiStatus(clientWith((async () => Promise.reject(new TypeError("Network request failed"))) as typeof fetch))).toBe(
      "unavailable",
    );
  });

  it("is unavailable when the answer takes longer than the timeout", async () => {
    // The stub answers only when the request's signal aborts. Node's Request follows the caller's
    // signal through a weak reference: the test keeps the request, so it is not collected first.
    const seen: Request[] = [];
    const hanging = (req: Request) =>
      new Promise<Response>((_, reject) => {
        seen.push(req);
        req.signal.addEventListener("abort", () => reject(new DOMException("aborted", "AbortError")));
      });
    expect(await readApiStatus(clientWith(hanging as unknown as typeof fetch), 50)).toBe("unavailable");
    expect(seen[0].signal.aborted).toBe(true);
  });
});
