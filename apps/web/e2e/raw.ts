import { readFileSync } from "node:fs";
import { Agent, type IncomingHttpHeaders, request } from "node:http";
import { fileURLToPath } from "node:url";

// Requests to the built server over connections the tests choose, which a browser does not allow: their
// peer address, their reuse, and each line of their headers.
export const STUB = "http://127.0.0.1:4010";

export type Answer = { status: number; headers: IncomingHttpHeaders; body: string; clientPort: number };
export type Raw = { method?: string; path: string; forwardedFor?: string[]; headers?: Record<string, string>; agent?: Agent };

/** Connections kept open, at most `maxSockets`, from `localAddress`: the server knows 127.0.0.1 as its proxy. */
export const connections = (maxSockets: number, localAddress = "127.0.0.1") => new Agent({ keepAlive: true, maxSockets, localAddress });

export function send({ method = "GET", path, forwardedFor = [], headers = {}, agent }: Raw): Promise<Answer> {
  return new Promise((resolve, reject) => {
    const sent = request(
      {
        host: "127.0.0.1",
        port: 3100,
        method,
        path,
        agent,
        headers: { ...(method !== "GET" && { "X-CSRF": "1", "content-length": "0" }), ...headers, "X-Forwarded-For": forwardedFor },
      },
      (response) => {
        const clientPort = sent.socket!.localPort!;
        const chunks: Buffer[] = [];
        response.on("data", (chunk: Buffer) => chunks.push(chunk));
        response.on("end", () =>
          resolve({ status: response.statusCode!, headers: response.headers, body: Buffer.concat(chunks).toString(), clientPort }),
        );
      },
    );
    sent.on("error", reject);
    sent.end();
  });
}

/** A header that makes a request skip `src/proxy.ts` (ADR-ARCH-068 decision 2), with the key the build made. */
export function skipProxy(): Record<string, string> {
  const manifest = JSON.parse(readFileSync(fileURLToPath(new URL("../.next/prerender-manifest.json", import.meta.url)), "utf8")) as {
    preview: { previewModeId: string };
  };
  return { "x-prerender-revalidate": manifest.preview.previewModeId };
}
