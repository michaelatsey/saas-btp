// A stand-in for the API and the identity host during the screen tests: it answers the API's
// anonymous GET /api/v1/ping, and its state is set by the tests through POST /__stub/state:
// `available` (default true) and `delayMs` (default 0), the time it waits before answering, and
// `identityAvailable` (default true): when false, the identity host drops every connection.
// The identity host's sign-in is tests/support/fake-identity-host.mjs's: its authorization endpoint
// signs the person in at once, in place of the sign-in pages. POST /__stub/end-sessions ends every
// session it began. GET /__stub/person-requests lists the person requests it received, with the
// browser's address each one proved.
// Started by playwright.config.ts; never part of the application.
import { createServer } from "node:http";

import { createFakeIdentityHost } from "../tests/support/fake-identity-host.mjs";

const port = Number(process.env.STUB_PORT ?? 4010);
// The longest wait a test needs is 2.5s, under readApiStatus's 3s timeout; 5s leaves room to test
// that timeout. Anything else is refused: an unchecked delay would hold a timer and a response open
// for as long as a request asks.
const MAX_DELAY_MS = 5000;
const MAX_BODY_BYTES = 1024;
let available = true;
let identityAvailable = true;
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
  const nextIdentity = state.identityAvailable ?? true;
  if (typeof nextAvailable !== "boolean" || typeof nextIdentity !== "boolean") return null;
  if (!Number.isSafeInteger(nextDelay) || nextDelay < 0 || nextDelay > MAX_DELAY_MS) return null;
  return { available: nextAvailable, delayMs: nextDelay, identityAvailable: nextIdentity };
}

const identityHost = createFakeIdentityHost({
  origin: process.env.IDENTITY_ORIGIN,
  publicKey: process.env.WEB_CLIENT_PUBLIC_KEY,
  redirectUri: process.env.WEB_CLIENT_REDIRECT_URI,
});

async function toIdentityHost(req, res) {
  let body = "";
  for await (const chunk of req) body += chunk;
  const answer = await identityHost.handle({ method: req.method, url: req.url, headers: new Headers(req.headers), body });
  res.writeHead(answer.status, answer.headers).end(answer.body);
}

createServer((req, res) => {
  if (req.method === "POST" && req.url === "/__stub/end-sessions") {
    identityHost.endSessions();
    res.writeHead(204).end();
    return;
  }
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
      ({ available, delayMs, identityAvailable } = state);
      res.writeHead(204).end();
    });
    return;
  }
  if (req.method === "GET" && req.url === "/__stub/person-requests") {
    res.writeHead(200, { "content-type": "application/json" }).end(JSON.stringify(identityHost.personRequests));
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
  if (!identityAvailable) {
    req.socket.destroy();
    return;
  }
  toIdentityHost(req, res).catch(() => res.destroy());
}).listen(port, "127.0.0.1");
