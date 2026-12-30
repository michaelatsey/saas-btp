import "server-only";

import { listWorkspaces, readOrganization } from "@saas-btp/api-client";
import { cookies } from "next/headers";
import { connection } from "next/server";
import { cache } from "react";

import { holdsToken, sessionTokens } from "../bff/forward";
import { freshSession } from "../bff/refresh";
import { tokenEndpoint } from "../bff/token-endpoint";
import { serverClients } from "../clients";
import { readFoundingPageOpen } from "../config";
import { type Session, sessionStore } from "../session";
import { SESSION_COOKIE } from "../session/cookie";
import { readPageNumber } from "./access-platform";

/** A workspace the person can enter; without its company when that one cannot be read (INV-ACCESS-09). */
export type Workspace = { name: string; company?: string };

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
 * The workspaces of the person whose session the request's cookie names (BP-001 contract.md §2): names
 * only, read once for a page, whatever its parts that need them, and again for the next one. `timeoutMs` bounds the API's reads together. The
 * refresh before them keeps its own bounds: cut short, it could lose the token that replaces the one used.
 */
export const readWorkspaces = cache(async (timeoutMs = 5000): Promise<Workspaces> => {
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
    if (outcome === "unavailable") return unreadable("the session could not be refreshed");
    return await workspacesOf(outcome.session, AbortSignal.timeout(timeoutMs));
  } catch (error) {
    return unreadable(error instanceof Error ? error.message : "failed");
  }
});

/** The person's workspaces, and the number of the read of the page that asked for them. */
export async function readWorkspacesForPage(): Promise<{ workspaces: Workspaces; number: number }> {
  const number = await readPageNumber();
  return { workspaces: await readWorkspaces(), number };
}

function unreadable(cause: string): "unreadable" {
  console.error(`Workspaces not read: ${cause}`);
  return "unreadable";
}

async function workspacesOf(session: Session, signal: AbortSignal): Promise<Workspaces> {
  const token = session.data.api;
  if (!token) return "ended";
  const { api: client } = serverClients();
  const options = { client, signal, headers: { authorization: `Bearer ${token.value}` }, redirect: "error", cache: "no-store" } as const;
  const tokens = sessionTokens(session);
  // The answers are checked as the forwarded ones are: the contract's form, and no token of the session.
  const isName = (value: unknown): value is string => typeof value === "string" && !holdsToken(value, tokens);

  const { data, error, response } = await listWorkspaces(options);
  if (response?.status === 401) return "ended";
  if (response?.status !== 200 || error !== undefined) return unreadable(failure(response?.status, signal));
  if (!Array.isArray(data) || !data.every((item) => isName(item?.name) && typeof item.organizationId === "string")) {
    return unreadable("not the contract's answer");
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
  return data.map(({ name, organizationId }) => {
    const company = companies.get(organizationId);
    return company === undefined ? { name } : { name, company };
  });
}

/** Why a read gave nothing, in fixed words: neither a name nor a token enters the log. */
function failure(status: number | undefined, signal: AbortSignal): string {
  if (signal.aborted) return "no answer in time";
  if (status === undefined) return "no answer";
  return status === 200 ? "not the contract's answer" : `status ${status}`;
}
