// A stand-in for the API and the identity host during the screen tests: it answers the API's
// anonymous GET /api/v1/ping, and its state is set by the tests through POST /__stub/state:
// `available` (default true) and `delayMs` (default 0), the time it waits before answering, and
// `identityAvailable` (default true): when false, the identity host drops every connection. `person`
// (default "none"), one of PEOPLE, is who signs in from then on: each session keeps its own, so two
// browsers can be two persons. `tokenSeconds` (default 600) is how long the next access tokens last;
// under 30 s, the application refreshes them before each use. `available` and `delayMs` also hold for
// the API's two reads; `organizationAvailable` (default true; false, "ended" or "late") for the company of OWNED alone. The reads are GET /api/v1/workspaces and GET /api/v1/organizations/{id}.
// The identity host's sign-in is tests/support/fake-identity-host.mjs's: its authorization endpoint
// signs the person in at once, in place of the sign-in pages. POST /__stub/end-sessions ends every
// session it began. GET /__stub/person-requests lists the person requests it received, with the
// browser's address each one proved.
// POST /api/v1/organizations founds for a token the API accepts; once the person was given references, any other one is
// the API's 422 on `organizationId`, and one that someone else's company has, its 409. `foundingRefused`
// (default false) makes it answer 401, and a name that BP001-R7 refuses, the API's 422. POST /api/v1/founding-references gives each person their references
// (tests/support/fake-founding-references.mjs); a founding under one of them is then a company they can read,
// with its workspace.
// POST /__stub/founding changes what the next foundings meet and forgets nothing: `contactConfirmed` (false: the API's
// 403), `othersCompany`, the reference under which someone else's company now is, and `othersNext` (0 to 10), how many of
// the references that the next 409s record are someone else's too. `person` is who signs in next, and `sharedWith` one of
// PEOPLE who from then on enters the workspaces of every company founded so far.
// POST /__stub/cut is a 422 whose body is lost on the way.
// Every reference and company is forgotten when a test sets the state. GET /__stub/foundings lists the bodies it received, and
// GET /__stub/secrets what no answer nor log of the application may hold: every token and code issued, and
// each person's account identifier.
// GET /__stub/people gives `person` and the names of PEOPLE, for the command that opens the application on a computer.
// Started by playwright.config.ts and scripts/preview.mjs; never part of the application.
import { createServer } from "node:http";

import { createFakeFoundingReferences } from "../tests/support/fake-founding-references.mjs";
import { accountOf, createFakeIdentityHost } from "../tests/support/fake-identity-host.mjs";
import { companyOf, identifierOf, workspaceOf } from "../tests/support/fake-identifiers.mjs";

const port = Number(process.env.STUB_PORT ?? 4010);
// The longest wait a test needs is 2.5s, under readApiStatus's 3s timeout; 5s leaves room to test
// that timeout. Anything else is refused: an unchecked delay would hold a timer and a response open
// for as long as a request asks.
const MAX_DELAY_MS = 5000;
const MAX_BODY_BYTES = 1024;
let available = true;
let identityAvailable = true;
let delayMs = 0;
let person = "none";
let tokenSeconds = 600;
let foundingRefused = false;
/** What the API answers for the company of OWNED alone: true, false (503), "ended" (401), or "late", the company after 2 s. */
let organizationAvailable = true;
let contactConfirmed = true;
let othersNext = 0;
/** The bodies of the foundings received, refused ones included. */
const foundings = [];
const references = createFakeFoundingReferences();
/** The first workspace of each company founded under a reference, and who founded it. */
let foundedWorkspaces = [];

/** The two names of a founding, each with the one message the API has for it (ADR-ARCH-040). */
const NAME_MESSAGES = {
  organizationName: "The company name must hold 1 to 200 characters.",
  workspaceName: "The first workspace name must hold 1 to 200 characters.",
};

/** The API's refusal of the names that BP001-R7 refuses, if there is one. */
function nameRefusal(body) {
  const refused = Object.entries(NAME_MESSAGES).filter(([field]) => {
    const length = [...String(body[field] ?? "").replace(/^\p{White_Space}+|\p{White_Space}+$/gu, "")].length;
    return length === 0 || length > 200;
  });
  if (refused.length === 0) return undefined;
  const errors = Object.fromEntries(refused.map(([field, message]) => [field, [message]]));
  return { status: 422, body: { type: "https://tools.ietf.org/html/rfc4918#section-11.2", title: "One or more validation errors occurred.", status: 422, errors } };
}

/** The first of twenty companies, each with a name of its own. @param {number} count */
function some(count) {
  const names = ["Étanchéité du Littoral", "Kouassi BTP", "Lagune Construction", "Abidjan Travaux", "Façades de l'Ouest", "Charpentes Réunies", "Électricité Moderne"];
  return Array.from({ length: count }, (_, index) => names[index] ?? `Entreprise générale ${index + 1}`).map((name) => ({ name, company: name }));
}

/**
 * What the API lets each person see: their workspaces, each with its company's name, or null for one it answers 404. Each is in a
 * company of its own, unless `of` is the place of the one whose company it shares. Identifiers: tests/support/fake-identifiers.mjs.
 */
const PEOPLE = {
  none: [],
  one: [{ name: "Chantier Nord", company: "Entreprise de test" }],
  port: [{ name: "Société du Port", company: "Société du Port" }],
  "same-name": [{ name: "Kouadio BTP", company: "Kouadio BTP" }],
  several: [
    { name: "Chantier Nord", company: "Entreprise de test" },
    { name: "Kouadio BTP", company: "Kouadio BTP" },
    { name: "Travaux de la rive sud", company: null },
    // As long as BP001-R7 allows, 200 characters, with no place to break it.
    { name: "Réhabilitation", company: `${"Constructions".repeat(15)}Bâtis` },
  ],
  "long-name": [{ name: "Réhabilitation du groupe scolaire de la rive sud", company: `Société ${"Constructions".repeat(9)}` }],
  // Two workspaces of one company, and another company.
  "two-companies": [
    { name: "Chantier Nord", company: "Entreprise de test" },
    { name: "Chantier Sud", company: "Entreprise de test", of: 0 },
    { name: "Kouadio BTP", company: "Kouadio BTP" },
  ],
  three: [
    { name: "Kouassi BTP", company: "Kouassi BTP" },
    { name: "Lagune Construction", company: "Lagune Construction" },
    { name: "Abidjan Travaux", company: "Abidjan Travaux" },
  ],
  // As many as the company's panel shows without a search, one more, and more than it shows at once.
  six: some(6),
  seven: some(7),
  twenty: some(20),
  // One name for three companies: the first one's workspace tells it apart, the two others have one name there too.
  alike: [
    { name: "Chantier Nord", company: "Kouassi BTP" },
    { name: "Chantier Sud", company: "Kouassi BTP" },
    { name: "Chantier Sud", company: "Kouassi BTP" },
  ],
  // The ends of their identifiers are the same too (tests/support/fake-identifiers.mjs).
  "alike-ends": [
    { name: "Chantier Sud", company: "Kouassi BTP" },
    { name: "Chantier Sud", company: "Kouassi BTP" },
  ],
  // What tells them apart is longer than a phone is wide.
  "alike-long": [
    { name: "Réhabilitation du groupe scolaire de la rive sud et de ses abords, première tranche", company: "Kouassi BTP" },
    { name: "Réhabilitation du groupe scolaire de la rive sud et de ses abords, deuxième tranche", company: "Kouassi BTP" },
  ],
  // Two companies that the API answers 404, the first with two workspaces, one of them named as the other company's.
  "alike-unread": [
    { name: "Chantier Nord", company: null },
    { name: "Chantier Sud", company: null, of: 0 },
    { name: "Chantier Sud", company: null },
  ],
  // They also own a company whose workspaces they do not enter (OWNED).
  owner: [{ name: "Chantier Nord", company: "Entreprise de test" }],
  "owner-alone": [],
  // A company that bears a person's whole name.
  "own-name": [{ name: "Aïcha N'Guessan", company: "Aïcha N'Guessan" }],
  // An initial whose capitals are three letters, beside one of the widest.
  "wide-initials": [{ name: "Wagram ﬃ", company: "Wagram ﬃ" }],
  "company-hidden": [{ name: "Chantier Nord", company: null }],
  // Their session ends between the two reads: the API answers 401 to the second.
  "ended-meanwhile": [{ name: "Chantier Nord", company: 401 }],
  // Never the real API's answers: TOKEN stands for the access token the request carries.
  "token-in-workspace": [{ name: "TOKEN", company: "Entreprise de test" }],
  "token-in-company": [{ name: "Chantier Nord", company: "Chez TOKEN" }],
};

/** The company that a person owns without entering one of its workspaces: the API gives it by its identifier, `companyOf(person, 9)`. */
const OWNED = { owner: "Société de la lagune", "owner-alone": "Société de la lagune" };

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
  const nextPerson = state.person ?? "none";
  const nextSeconds = state.tokenSeconds ?? 600;
  const nextRefused = state.foundingRefused ?? false;
  const nextOrganization = state.organizationAvailable ?? true;
  if (![true, false, "ended", "late"].includes(nextOrganization)) return null;
  if (typeof nextAvailable !== "boolean" || typeof nextIdentity !== "boolean" || typeof nextRefused !== "boolean") return null;
  if (!Number.isSafeInteger(nextDelay) || nextDelay < 0 || nextDelay > MAX_DELAY_MS) return null;
  if (typeof nextPerson !== "string" || !Object.hasOwn(PEOPLE, nextPerson)) return null;
  if (!Number.isSafeInteger(nextSeconds) || nextSeconds < 1 || nextSeconds > 600) return null;
  return { available: nextAvailable, delayMs: nextDelay, identityAvailable: nextIdentity, person: nextPerson, tokenSeconds: nextSeconds, foundingRefused: nextRefused, organizationAvailable: nextOrganization };
}

const identityHost = createFakeIdentityHost({
  origin: process.env.IDENTITY_ORIGIN,
  publicKey: process.env.WEB_CLIENT_PUBLIC_KEY,
  redirectUri: process.env.WEB_CLIENT_REDIRECT_URI,
  person: () => person,
  tokenSeconds: () => tokenSeconds,
});

/** The API's answer to one of its two reads, for the person whose token the request carries. */
function readOfApi(path, headers) {
  if (!available) return { status: 503 };
  const caller = identityHost.apiCaller(headers);
  if (caller === undefined) return { status: 401 };
  const token = (headers.get("authorization") ?? "").replace(/^Bearer /, "");
  const shown = (name) => name.replace("TOKEN", token);
  const organizationId = ({ of }, index) => companyOf(caller, of ?? index);
  if (path === "/api/v1/workspaces") {
    const founded = foundedWorkspaces.filter(({ founder }) => founder === caller).map(({ organizationId, name }) => ({ id: identifierOf(`first workspace of ${organizationId}`), name, organizationId }));
    return { status: 200, body: [...PEOPLE[caller].map((one, index) => ({ id: workspaceOf(caller, index), name: shown(one.name), organizationId: organizationId(one, index) })), ...founded] };
  }
  const asked = path.split("/").at(-1);
  if (organizationAvailable === false && asked === companyOf(caller, 9)) return { status: 503 };
  if (organizationAvailable === "ended" && asked === companyOf(caller, 9)) return { status: 401 };
  if (OWNED[caller] && asked === companyOf(caller, 9)) return { status: 200, body: { id: asked, name: OWNED[caller], status: "declared" } };
  const entered = foundedWorkspaces.find(({ founder, organizationId }) => founder === caller && organizationId === asked);
  const founded = references.read(entered?.of ?? caller, asked);
  if (founded.status === 200) return founded;
  const found = PEOPLE[caller].find((one, index) => asked === organizationId(one, index));
  if (found?.company === 401) return { status: 401 };
  return found?.company ? { status: 200, body: { id: asked, name: shown(found.company), status: "declared" } } : { status: 404 };
}

async function jsonOf(req) {
  let text = "";
  for await (const chunk of req) text += chunk;
  return JSON.parse(text);
}

async function referenceAnswer(req) {
  const body = await jsonOf(req);
  if (!available) return { status: 503 };
  const caller = identityHost.apiCaller(new Headers(req.headers));
  return caller === undefined ? { status: 401 } : references.give(caller, body);
}

/** The API's answer to a founding, kept in `foundings`. */
async function foundingAnswer(req) {
  const body = await jsonOf(req);
  foundings.push(body);
  if (!available) return { status: 503 };
  const caller = identityHost.apiCaller(new Headers(req.headers));
  if (foundingRefused || caller === undefined) return { status: 401 };
  const refusal = nameRefusal(body);
  if (refusal) return refusal;
  if (!contactConfirmed) return { status: 403, body: { title: "The contact must be confirmed.", status: 403 } };
  // A replay: the company as it was founded, whatever the names sent (contract.md §3).
  const founded = references.read(caller, body.organizationId);
  if (founded.status === 200) return founded;
  if (references.hasReferences(caller) && !references.isReference(caller, body.organizationId)) {
    return { status: 422, body: { title: "One or more validation errors occurred.", status: 422, errors: { organizationId: ["The reference is not one of the caller's."] } } };
  }
  if (references.isOthers(caller, body.organizationId)) {
    const refused = references.refuse(caller, body.organizationId, body.replacementId);
    if (othersNext > 0 && references.isReference(caller, body.replacementId)) {
      othersNext -= 1;
      references.commit("someone else", body.replacementId, "Société d'une autre personne");
    }
    return refused;
  }
  if (references.isReference(caller, body.organizationId)) {
    references.commit(caller, body.organizationId, body.organizationName);
    foundedWorkspaces.push({ founder: caller, organizationId: body.organizationId, name: body.workspaceName });
  }
  return { status: 201, body: { id: body.organizationId, name: body.organizationName, status: "declared" } };
}

async function setFounding(req) {
  const body = await jsonOf(req);
  const confirmed = body.contactConfirmed ?? contactConfirmed;
  if (typeof confirmed !== "boolean" || !["undefined", "string"].includes(typeof body.othersCompany)) return 400;
  const next = body.othersNext ?? othersNext;
  if (!Number.isSafeInteger(next) || next < 0 || next > 10) return 400;
  if ([body.person, body.sharedWith].some((who) => who !== undefined && !Object.hasOwn(PEOPLE, who))) return 400;
  person = body.person ?? person;
  if (body.sharedWith) foundedWorkspaces.push(...foundedWorkspaces.map((workspace) => ({ ...workspace, founder: body.sharedWith, of: workspace.founder })));
  contactConfirmed = confirmed;
  othersNext = next;
  if (body.othersCompany) references.commit("someone else", body.othersCompany, "Société d'une autre personne");
  return 204;
}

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
      ({ available, delayMs, identityAvailable, person, tokenSeconds, foundingRefused, organizationAvailable } = state);
      references.clear();
      contactConfirmed = true;
      othersNext = 0;
      foundedWorkspaces = [];
      res.writeHead(204).end();
    });
    return;
  }
  if (req.method === "POST" && req.url === "/__stub/founding") {
    setFounding(req).then((status) => res.writeHead(status).end(), () => res.writeHead(400).end());
    return;
  }
  if (req.method === "GET" && req.url === "/__stub/person-requests") {
    res.writeHead(200, { "content-type": "application/json" }).end(JSON.stringify(identityHost.personRequests));
    return;
  }
  if (req.method === "GET" && req.url === "/__stub/foundings") {
    res.writeHead(200, { "content-type": "application/json" }).end(JSON.stringify(foundings));
    return;
  }
  if (req.method === "GET" && req.url === "/__stub/people") {
    res.writeHead(200, { "content-type": "application/json" }).end(JSON.stringify({ person, people: Object.keys(PEOPLE) }));
    return;
  }
  if (req.method === "GET" && req.url === "/__stub/secrets") {
    const secrets = { issued: identityHost.issued, accounts: Object.keys(PEOPLE).map(accountOf) };
    res.writeHead(200, { "content-type": "application/json" }).end(JSON.stringify(secrets));
    return;
  }
  if (req.method === "POST" && ["/api/v1/organizations", "/api/v1/founding-references"].includes(req.url)) {
    (req.url.endsWith("/organizations") ? foundingAnswer : referenceAnswer)(req).then(
      ({ status, body }) => res.writeHead(status, body && { "content-type": status === 422 ? "application/problem+json" : "application/json" }).end(body && JSON.stringify(body)),
      () => res.writeHead(400).end(),
    );
    return;
  }
  if (req.method === "POST" && req.url === "/__stub/cut") {
    res.writeHead(422, { "content-type": "application/problem+json", "content-length": "1000" });
    res.write('{"errors":{', () => setTimeout(() => res.destroy(), 50));
    return;
  }
  // A page's data whose connection is lost on the way.
  if (req.method === "GET" && req.url === "/__stub/cut") {
    res.writeHead(200, { "content-type": "text/x-component", "content-length": "1000" });
    res.write("0:{", () => setTimeout(() => res.destroy(), 50));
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
  if (req.method === "GET" && /^\/api\/v1\/(workspaces$|organizations\/)/.test(req.url)) {
    setTimeout(() => {
      const { status, body } = readOfApi(req.url, new Headers(req.headers));
      res.writeHead(status, body && { "content-type": "application/json" }).end(body && JSON.stringify(body));
    }, organizationAvailable === "late" && Object.keys(OWNED).some((owner) => req.url.endsWith(companyOf(owner, 9))) ? 2000 : delayMs);
    return;
  }
  if (!identityAvailable) {
    req.socket.destroy();
    return;
  }
  toIdentityHost(req, res).catch(() => res.destroy());
}).listen(port, "127.0.0.1");
