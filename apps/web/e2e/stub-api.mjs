// A stand-in for the API and the identity host during the screen tests: it answers the API's
// anonymous GET /api/v1/ping, and its state is set by the tests through POST /__stub/state:
// `available` (default true) and `delayMs` (default 0), the time it waits before answering.
// Started by playwright.config.ts; never part of the application.
import { createServer } from "node:http";

const port = Number(process.env.STUB_PORT ?? 4010);
// The longest wait a test needs is 2.5s, under readApiStatus's 3s timeout; 5s leaves room to test
// that timeout. Anything else is refused: an unchecked delay would hold a timer and a response open
// for as long as a request asks.
const MAX_DELAY_MS = 5000;
const MAX_BODY_BYTES = 1024;
let available = true;
let delayMs = 0;

/** The state a request body sets, or null when it is not one the tests need. */
function parseState(body) {
  let state;
  try {
    state = JSON.parse(body || "{}");
  } catch {
    return null;
  }
  if (typeof state !== "object" || state === null || Array.isArray(state)) return null;
  const nextAvailable = state.available ?? true;
  const nextDelay = state.delayMs ?? 0;
  if (typeof nextAvailable !== "boolean") return null;
  if (!Number.isSafeInteger(nextDelay) || nextDelay < 0 || nextDelay > MAX_DELAY_MS) return null;
  return { available: nextAvailable, delayMs: nextDelay };
}

createServer((req, res) => {
  if (req.method === "POST" && req.url === "/__stub/state") {
    let body = "";
    let tooLarge = false;
    req.on("data", (chunk) => {
      body += chunk;
      if (Buffer.byteLength(body) > MAX_BODY_BYTES) {
        tooLarge = true;
        body = "";
      }
    });
    req.on("end", () => {
      const state = tooLarge ? null : parseState(body);
      if (!state) {
        res.writeHead(400).end();
        return;
      }
      ({ available, delayMs } = state);
      res.writeHead(204).end();
    });
    return;
  }
  if (req.method === "GET" && req.url === "/__stub/health") {
    res.writeHead(200).end();
    return;
  }
  if (req.method === "GET" && req.url === "/api/v1/ping") {
    setTimeout(() => {
      if (available) {
        res.writeHead(200, { "content-type": "application/json" }).end(JSON.stringify({ status: "ok" }));
      } else {
        res.writeHead(503).end();
      }
    }, delayMs);
    return;
  }
  res.writeHead(404).end();
}).listen(port, "127.0.0.1");
