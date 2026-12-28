import { spawn } from "node:child_process";
import { readdirSync, readFileSync } from "node:fs";
import { createServer, type RequestListener, type Server } from "node:http";
import type { AddressInfo } from "node:net";
import { fileURLToPath } from "node:url";

import { afterEach, describe, expect, it } from "vitest";

// The probe the image's HEALTHCHECK runs (ADR-ARCH-068), run as Docker runs it: a process of its
// own, whose exit code is the answer.
const PROBE = fileURLToPath(new URL("../../healthcheck.mjs", import.meta.url));
const DOCKERFILE = fileURLToPath(new URL("../../Dockerfile", import.meta.url));

const servers: Server[] = [];

async function serve(listener: RequestListener): Promise<number> {
  const server = createServer(listener);
  servers.push(server);
  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  return (server.address() as AddressInfo).port;
}

function probe(port: number, env: Record<string, string> = {}): Promise<{ code: number | null; stderr: string; ms: number }> {
  return new Promise((resolve, reject) => {
    const start = performance.now();
    const child = spawn(process.execPath, [PROBE], { env: { NODE_ENV: "production", PORT: String(port), ...env }, stdio: ["ignore", "ignore", "pipe"] });
    let stderr = "";
    child.stderr.on("data", (chunk: Buffer) => (stderr += chunk.toString()));
    child.on("error", reject);
    child.on("close", (code) => resolve({ code, stderr, ms: performance.now() - start }));
  });
}

afterEach(() => {
  for (const server of servers.splice(0)) {
    server.closeAllConnections();
    server.close();
  }
});

describe("the image's health probe", () => {
  it("exits 0 on a 200 of GET /health/ready", async () => {
    let asked = "";
    const port = await serve((request, response) => {
      asked = `${request.method} ${request.url}`;
      response.end();
    });
    expect(await probe(port)).toMatchObject({ code: 0, stderr: "" });
    expect(asked).toBe("GET /health/ready");
  });

  it.each([503, 500, 404, 302])("exits 1 on a %i, naming it on one line, and follows no redirect", async (status) => {
    let requests = 0;
    const port = await serve((_request, response) => {
      requests += 1;
      // A redirect to a page that would answer 200.
      response.writeHead(requests === 1 ? status : 200, { location: "/" }).end();
    });
    const { code, stderr } = await probe(port);
    expect(code).toBe(1);
    expect(stderr).toMatch(new RegExp(`^[^\\n]*${status}[^\\n]*\\n$`));
    expect(requests).toBe(1);
  });

  it("exits 1 when nothing listens", async () => {
    const port = await serve(() => {});
    await new Promise((resolve) => servers.pop()?.close(resolve));
    expect((await probe(port)).code).toBe(1);
  });

  it.each<[string, RequestListener]>([
    ["never answers", () => {}],
    [
      "keeps sending a body that never ends",
      (_request, response) => {
        response.writeHead(200);
        const timer = setInterval(() => response.write("."), 200);
        response.on("close", () => clearInterval(timer));
      },
    ],
  ])("ends within its 4 seconds when the server %s", async (_case, listener) => {
    const { code, ms } = await probe(await serve(listener));
    expect(code).toBe(1);
    expect(ms).toBeLessThan(4900);
  }, 10_000);

  it("uses no proxy, whatever the environment says", async () => {
    const port = await serve((_request, response) => response.end());
    const proxy = "http://127.0.0.1:1";
    const env = { NODE_USE_ENV_PROXY: "1", HTTP_PROXY: proxy, http_proxy: proxy, HTTPS_PROXY: proxy };
    expect((await probe(port, env)).code).toBe(0);
  });
});

describe("the image's Dockerfile", () => {
  const dockerfile = readFileSync(DOCKERFILE, "utf8");

  it("runs the probe it copies, in exec form, with a timeout longer than the probe's", () => {
    const line = dockerfile.match(/^HEALTHCHECK .*$/m)?.[0] ?? "";
    expect(line).toMatch(/ CMD \["node", "\/app\/apps\/web\/healthcheck\.mjs"\]$/);
    expect(dockerfile).toMatch(/^COPY (?:\S+ )*apps\/web\/healthcheck\.mjs apps\/web\/$/m);
    const timeout = Number(line.match(/--timeout=(\d+)s/)?.[1]) * 1000;
    const deadline = Number(readFileSync(PROBE, "utf8").match(/DEADLINE_MS = (\d+)/)?.[1]);
    expect(deadline).toBeGreaterThan(0);
    expect(timeout).toBeGreaterThan(deadline);
  });

  // The build output holds the fonts alone, and their licences go with every copy of them (ADR-ARCH-092). A file a
  // COPY names and the build context lacks fails the image's build, which CI runs on every pull request.
  it("copies the licence of each font into the final stage", () => {
    const fonts = readdirSync(fileURLToPath(new URL("../../src/components/fonts/", import.meta.url))).filter((name) => name.endsWith(".woff2"));
    expect(fonts).toHaveLength(2);
    const final = dockerfile.slice(dockerfile.lastIndexOf("\nFROM "));
    const copied = final.match(/^COPY (.*) apps\/web\/licences\/$/m)?.[1].split(" ");
    expect(copied).toEqual(fonts.map((name) => `apps/web/src/components/fonts/${name.replace(".woff2", "-OFL.txt")}`));
  });

  it("starts every stage from one base image, pinned by digest", () => {
    const froms = [...dockerfile.matchAll(/^FROM (\S+)(?: AS (\S+))?$/gm)];
    const stages = new Set(froms.map(([, , name]) => name));
    const external = froms.map(([, image]) => image).filter((image) => !stages.has(image));
    expect(external).toHaveLength(1);
    expect(external[0]).toMatch(/@sha256:[0-9a-f]{64}$/);
  });
});
