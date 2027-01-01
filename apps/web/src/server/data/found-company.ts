import "server-only";

import { listWorkspaces, readOrganization } from "@saas-btp/api-client";
import { cookies } from "next/headers";
import { connection } from "next/server";
import { cache } from "react";

import { isCompanyId } from "@/lib/company-address";

import { holdsToken, sessionTokens } from "../bff/forward";
import { freshSession } from "../bff/refresh";
import { tokenEndpoint } from "../bff/token-endpoint";
import { serverClients } from "../clients";
import { readFoundingPageOpen } from "../config";
import { type Session, sessionStore } from "../session";
import { SESSION_COOKIE } from "../session/cookie";
import { readPageNumber } from "./access-platform";

/**
 * A workspace the person can enter, and the company it belongs to, by their identifiers, which are canonical: that of the
 * company makes an address (ADR-ARCH-098). Without the company's name when that one cannot be read (INV-ACCESS-09).
 */
export type Workspace = { id: string; organizationId: string; name: string; company?: string };

/**
 * `ended`: the session is over, the person signs in again. `unreadable`: nothing is known of their
 * workspaces, which is not the empty list of a person who has none (BP001-AC-26).
 */
export type Workspaces = Workspace[] | "ended" | "unreadable";

/** Whether a person may found a company from a page of this server, asked at each request (`FOUNDING_PAGE_OPEN`). */
export async function foundingPageIsOpen(): Promise<boolean> {
  await connection();
  return readFoundingPageOpen();
}

/** How many companies one page asks the API for at a time, whatever the number of workspaces. */
const READERS = 5;

/**
 * The workspaces of the person whose session the request's cookie names (BP-001 contract.md §2): identifiers and
 * names only, read once for a page, whatever its parts that need them, and again for the next one. `timeoutMs` bounds the API's reads together. The
 * refresh before them keeps its own bounds: cut short, it could lose the token that replaces the one used.
 */
export const readWorkspaces = cache(async (timeoutMs = 5000): Promise<Workspaces> => {
  return forPerson("Workspaces", (session) => workspacesOf(session, AbortSignal.timeout(timeoutMs)));
});

/** What `read` gives with the person's own session, its token refreshed first; `what` names it in the log. */
async function forPerson<T>(what: string, read: (session: Session) => Promise<T>): Promise<T | "ended" | "unreadable"> {
  const id = (await cookies()).get(SESSION_COOKIE)?.value;
  if (!id) return "ended";
  // The store reads the clock, which Cache Components accept at request time only.
  await connection();
  try {
    const store = sessionStore();
    const found = store.read(id);
    if (!found) return "ended";
    const outcome = await freshSession(found, "api", { store, tokens: tokenEndpoint });
    if (outcome === "ended") return "ended";
    if (outcome === "unavailable") return unreadable(what, "the session could not be refreshed");
    return await read(outcome.session);
  } catch (error) {
    return unreadable(what, error instanceof Error ? error.message : "failed");
  }
}

/** The companies of the workspaces that the person may enter, by their identifiers; undefined when they were not read. */
export async function readCompanyIds(): Promise<string[] | undefined> {
  const workspaces = await readWorkspaces();
  return Array.isArray(workspaces) ? [...new Set(workspaces.map(({ organizationId }) => organizationId))] : undefined;
}

/**
 * What a page of a company finds of it. `workspaces`: the identifiers of those that the person may enter there; none for
 * a company that they own without entering one. `hidden`: it is not theirs, does not exist, or is no identifier of a
 * company, which nothing tells apart (ADR-ARCH-098 section 6); `alone`: nor do they enter any other.
 */
export type CompanyAccess = { workspaces: string[] } | { hidden: true; alone: boolean } | "ended" | "unreadable";

/**
 * Whether a company is the person's, asked by each of its pages (ADR-ARCH-098 section 6). `settings`: for a page of
 * « Réglages », a company that the API lets them read is theirs too, since an owner may enter no workspace (INV-ACCESS-05).
 */
export async function readCompanyAccess(companyId: string, { settings = false, timeoutMs = 5000 } = {}): Promise<CompanyAccess> {
  const workspaces = await readWorkspaces();
  if (!Array.isArray(workspaces)) return workspaces;
  const own = workspaces.filter(({ organizationId }) => organizationId === companyId);
  if (own.length > 0) return { workspaces: own.map(({ id }) => id) };
  const hidden = { hidden: true, alone: workspaces.length === 0 } as const;
  if (!settings || !isCompanyId(companyId)) return hidden;
  return forPerson("Organization", async (session) => {
    const token = session.data.api;
    if (!token) return "ended";
    const signal = AbortSignal.timeout(timeoutMs);
    const { data, error, response } = await readOrganization({ ...asPerson(token.value, signal), path: { id: companyId } });
    const status = response?.status;
    if (status === 401) return "ended";
    if (status === 404) return hidden;
    if (status === 200 && error === undefined && data?.id === companyId) return { workspaces: [] };
    return unreadable("Organization", failure(status, signal));
  });
}

/** The person's workspaces, and the number of the read of the page that asked for them. */
export async function readWorkspacesForPage(): Promise<{ workspaces: Workspaces; number: number }> {
  const number = await readPageNumber();
  return { workspaces: await readWorkspaces(), number };
}

function unreadable(what: string, cause: string): "unreadable" {
  console.error(`${what} not read: ${cause}`);
  return "unreadable";
}

/** How the API is asked: with the person's token, nothing kept, no redirect followed. */
const asPerson = (token: string, signal: AbortSignal) =>
  ({ client: serverClients().api, signal, headers: { authorization: `Bearer ${token}` }, redirect: "error", cache: "no-store" }) as const;

async function workspacesOf(session: Session, signal: AbortSignal): Promise<Workspaces> {
  const token = session.data.api;
  if (!token) return "ended";
  const options = asPerson(token.value, signal);
  const tokens = sessionTokens(session);
  // The answers are checked as the forwarded ones are: the contract's form, and no token of the session.
  const isName = (value: unknown): value is string => typeof value === "string" && !holdsToken(value, tokens);

  const { data, error, response } = await listWorkspaces(options);
  if (response?.status === 401) return "ended";
  if (response?.status !== 200 || error !== undefined) return unreadable("Workspaces", failure(response?.status, signal));
  if (!Array.isArray(data) || !data.every((item) => isName(item?.name) && isCompanyId(item.organizationId) && isCompanyId(item.id))) {
    return unreadable("Workspaces", "not the contract's answer");
  }

  const companies = new Map<string, string>();
  let ended = false;
  // The readers share one list: each takes the next company once it has read its own, until the time is over.
  const next = new Set(data.map((workspace) => workspace.organizationId)).values();
  const reader = async () => {
    for (const id of next) {
      const read = await readOrganization({ ...options, path: { id } });
      const status = read.response?.status;
      const name: unknown = status === 200 && read.error === undefined ? read.data?.name : undefined;
      if (status === 401) ended = true;
      else if (isName(name)) companies.set(id, name);
      // A 404 is expected: a person may enter a workspace without belonging to its company (INV-ACCESS-05).
      else if (status !== 404) console.error(`Organization not read: ${failure(status, signal)}`);
      if (ended || signal.aborted) return;
    }
  };
  await Promise.all(Array.from({ length: READERS }, reader));
  if (ended) return "ended";
  return data.map(({ id, name, organizationId }) => {
    const company = companies.get(organizationId);
    return { id, organizationId, name, ...(company !== undefined && { company }) };
  });
}

/** Why a read gave nothing, in fixed words: neither a name nor a token enters the log. */
function failure(status: number | undefined, signal: AbortSignal): string {
  if (signal.aborted) return "no answer in time";
  if (status === undefined) return "no answer";
  return status === 200 ? "not the contract's answer" : `status ${status}`;
}
