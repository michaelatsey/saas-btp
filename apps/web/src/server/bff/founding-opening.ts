import "server-only";

import type { NextRequest } from "next/server";

import type { ServerClients } from "../clients";
import { ServerConfigError } from "../config";
import type { Session } from "../session/store";
import { csrfRefusal } from "./csrf";
import { answer, destination, fault, relay, sessionTokens, wholeBody } from "./forward";
import { type Account, ANOTHER_AUTHOR, type CallerDependencies, jsonObject, signedIn } from "./founding";
import type { RefreshOutcome } from "./refresh";
import { uuidV7 } from "./uuid-v7";

// What a founding page asks around a founding (BP-001 contract.md §6, ADR-ARCH-090 points 2 and 5): the
// reference to found with, and whether a founding came to exist. Neither founds anything, so both use the
// session's token as every other route does. No page gets a reference before every company of the account that
// the person was not shown.
//
// The log holds fixed sentences and a status only: never a token, a name, nor the account's identifier.

/** For all the calls to the API of one request. */
const API_WAIT_MS = 10_000;

const UUID = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;
const UUID_V7 = /^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i;

export type OpeningDependencies = CallerDependencies & {
  clients: ServerClients;
  /** The session with a usable token for the API, refreshed if need be (./refresh.ts). */
  freshSession: (session: Session) => Promise<RefreshOutcome>;
};

type Company = { id: string; name: string; status: "declared" | "verified" };
type Outstanding = { id: string; organization: Company | null; previousOrganizations: Company[] };

/** The API's answer: a 200's body, still to be checked, or the status of an answer that has none; 502 for any other. */
type ApiAnswer = { status: 200; body: unknown } | { status: 401 | 404 | 502 };
type AuthorsApi = {
  ask: (method: "GET" | "POST", segments: readonly string[], body?: object) => Promise<ApiAnswer>;
  /** The answer to the page, unless it holds the account's identifier. */
  give: (body: object) => Response;
  account: Account;
};

/** The calls to the API for the author's session, or the answer that says why there are none. */
async function apiFor(request: NextRequest, author: string, deps: OpeningDependencies): Promise<AuthorsApi | Response> {
  const caller = signedIn(request, deps);
  if (caller instanceof Response) return caller;
  const { session, account } = caller;
  if (author !== account.author) return answer(ANOTHER_AUTHOR);
  let outcome: RefreshOutcome;
  try {
    outcome = await deps.freshSession(session);
  } catch (error) {
    if (!(error instanceof ServerConfigError)) console.error("Founding: the session could not be refreshed.");
    return fault(error, "Founding: session not refreshed");
  }
  if (outcome === "ended") return answer(401);
  if (outcome === "unavailable") return answer(503);
  const token = outcome.session.data.api;
  if (!token) return answer(401);

  const secrets = [...sessionTokens(outcome.session), ...sessionTokens(session), account.id];
  const fetchImpl = deps.clients.api.getConfig().fetch ?? globalThis.fetch;
  const signal = AbortSignal.timeout(API_WAIT_MS);
  const ask: AuthorsApi["ask"] = async (method, segments, body) => {
    const failed = (why: string): ApiAnswer => {
      console.error(`Founding: ${method} ${segments[0]} not answered: ${why}.`);
      return { status: 502 };
    };
    const refused = (): ApiAnswer => {
      console.error(`Founding: ${method} ${segments[0]} answered, but the answer was refused.`);
      return { status: 502 };
    };
    const url = destination("api", segments, "", deps.clients);
    if (!url) return failed("the API's address is not usable");
    try {
      const upstream = await fetchImpl(url.href, {
        method,
        headers: { authorization: `Bearer ${token.value}`, accept: "application/json", ...(body && { "content-type": "application/json" }) },
        ...(body && { body: JSON.stringify(body) }),
        redirect: "error",
        cache: "no-store",
        signal,
      });
      // Refused as the generic forward refuses it: what is not JSON, or holds a secret, is a 502.
      const relayed = await relay(upstream, secrets);
      if (relayed.status === 200 && relayed.body !== null) return { status: 200, body: await relayed.json() };
      if (relayed.status === 401) return { status: 401 };
      // The API's own 404 has no body (contract.md §2): one that has says nothing of the company.
      if (relayed.status === 404 && relayed.body === null) return { status: 404 };
      // Left with one of these, the API did answer, and the checks above refused it. Any other status is its own failure.
      if (upstream.ok || upstream.status === 401 || upstream.status === 404) return refused();
      return failed(`status ${upstream.status}`);
    } catch {
      return failed(signal.aborted ? "no answer in time" : "no answer that can be read");
    }
  };
  // Compared in any letter case, on what is about to be sent: the identifiers were put in lower case since `relay`
  // checked the API's text, and the account's own is a UUIDv7, as a reference is.
  const give = (body: object) => {
    if (!JSON.stringify(body).toLowerCase().includes(account.id.toLowerCase())) return Response.json(body, { headers: { "cache-control": "no-store" } });
    console.error("Founding: the API's answer holds the account's identifier.");
    return answer(502);
  };
  return { ask, give, account };
}

/** The company, from its checked fields only; undefined when it is not the contract's. */
function readCompany(value: unknown): Company | undefined {
  if (typeof value !== "object" || value === null) return undefined;
  const { id, name, status } = value as Record<string, unknown>;
  if (typeof id !== "string" || !UUID_V7.test(id) || typeof name !== "string" || name === "") return undefined;
  if (status !== "declared" && status !== "verified") return undefined;
  return { id: id.toLowerCase(), name, status };
}

/** The answer of `POST /api/v1/founding-references`; undefined when it is not the contract's. */
function readOutstanding(value: unknown): Outstanding | undefined {
  if (typeof value !== "object" || value === null) return undefined;
  const { id: given, organization: under, previousOrganizations: earlier } = value as Record<string, unknown>;
  if (typeof given !== "string" || !UUID_V7.test(given) || !Array.isArray(earlier)) return undefined;
  const id = given.toLowerCase();
  const organization = under === null ? null : readCompany(under);
  if (organization === undefined || (organization !== null && organization.id !== id)) return undefined;
  const previousOrganizations = earlier.map(readCompany).filter((company) => company !== undefined);
  // Each reference is given once: neither this one nor an earlier one comes back.
  const distinct = new Set([id, ...previousOrganizations.map((company) => company.id)]);
  if (previousOrganizations.length !== earlier.length || distinct.size !== earlier.length + 1) return undefined;
  return { id, organization, previousOrganizations };
}

function readOpening(body: ArrayBuffer): { author: string; shown: Set<string>; follows: string | undefined } | undefined {
  const { author, shown, follows } = jsonObject(body) ?? {};
  const isUuid = (value: unknown): value is string => typeof value === "string" && UUID.test(value);
  if (typeof author !== "string" || !Array.isArray(shown) || !shown.every(isUuid)) return undefined;
  if (follows !== undefined && follows !== null && !isUuid(follows)) return undefined;
  return { author, shown: new Set(shown.map((id) => id.toLowerCase())), follows: follows?.toLowerCase() };
}

/** `POST /bff/founding/opening`: the companies the person was not shown, or the reference and its author. */
export async function openFounding(request: NextRequest, deps: OpeningDependencies): Promise<Response> {
  const refusal = csrfRefusal(request);
  if (refusal) return refusal;
  let body: ArrayBuffer | undefined;
  try {
    body = await wholeBody(request);
  } catch {
    return answer(400);
  }
  if (!body) return answer(413);
  const asked = readOpening(body);
  if (!asked) return answer(400);
  const api = await apiFor(request, asked.author, deps);
  if (api instanceof Response) return api;

  // Every company of the answers received, the references followed included.
  const seen = new Set<string>();
  let { follows } = asked;
  for (;;) {
    const answered = await api.ask("POST", ["founding-references"], { proposedId: uuidV7(), ...(follows !== undefined && { follows }) });
    if (answered.status !== 200) return answer(answered.status === 401 ? 401 : 502);
    const outstanding = readOutstanding(answered.body);
    // Compared with the earlier answers only: in its own, a reference may have its company.
    if (!outstanding || seen.has(outstanding.id)) {
      console.error("Founding: the reference given is not the contract's answer.");
      return answer(502);
    }
    const { id, organization, previousOrganizations } = outstanding;
    const companies = [...(organization ? [organization] : []), ...previousOrganizations];
    for (const company of companies) seen.add(company.id);
    const organizations = companies.filter((company) => !asked.shown.has(company.id));
    if (organizations.length > 0) return api.give({ organizations });
    if (!organization) return api.give({ reference: id, author: api.account.author });
    follows = id;
  }
}

/**
 * `GET /bff/founding/{reference}?author=`: 200 with the company, 404 when the API shows none, which does not
 * prove that none will come (ADR-ARCH-090 point 5), any other answer when it could not be read.
 */
export async function readFounding(request: NextRequest, reference: string, deps: OpeningDependencies): Promise<Response> {
  const author = new URL(request.url).searchParams.get("author");
  if (author === null || !UUID.test(reference)) return answer(400);
  const api = await apiFor(request, author, deps);
  if (api instanceof Response) return api;
  const id = reference.toLowerCase();
  const answered = await api.ask("GET", ["organizations", id]);
  if (answered.status !== 200) return answer(answered.status);
  const company = readCompany(answered.body);
  if (company?.id === id) return api.give(company);
  console.error("Founding: the company read is not the contract's answer.");
  return answer(502);
}
