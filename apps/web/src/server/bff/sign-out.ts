import "server-only";

import { endCurrentSession } from "@saas-btp/identity-client";
import { type NextRequest, NextResponse } from "next/server";

import { browserAddress } from "../browser-address";
import { serverClients } from "../clients";
import { readSignInConfig, ServerConfigError } from "../config";
import { sessionStore } from "../session";
import { clearLoginCookie, clearSessionCookie, readSessionId } from "../session/cookie";
import type { Session } from "../session/store";
import { CLIENT_ADDRESS_HEADER, clientAddressProof } from "./client-address-proof";
import { csrfRefusal } from "./csrf";
import { freshSession } from "./refresh";
import { type TokenEndpoint, tokenEndpoint } from "./token-endpoint";

// Signing out of the web application (BP-002 TSK-10, contract.md §3.2): the identity host is asked to
// end its session first, while the BFF still holds a token for it, then the BFF's session is deleted
// and the cookie cleared, whatever the identity host answered: on a shared computer, the next person
// must not find the session open.
//
// A refresh in progress does not bring the session back: it only updates the row, which the deletion
// removes whoever holds the lease (../session/store.ts).
//
// The log holds a fixed sentence, a status or a setting's name: never a token.

/** How long the sign-out waits for the identity host, a refresh in progress included. */
const HOST_LIMIT_MS = 10_000;

/**
 * What the identity host said of its session: `ended`, by its own answer to this request;
 * `unconfirmed`, anything else, a cookie whose session is gone included, since a former sign-out whose
 * answer was lost may not have been confirmed; `none`, the browser named no session.
 */
type HostOutcome = "ended" | "unconfirmed" | "none";

/**
 * 200 once the BFF's session is over; 503 when it could not be deleted, its former identifier still
 * opening it. The cookies are cleared in both cases.
 */
export async function signOut(request: NextRequest, hostLimitMs: number = HOST_LIMIT_MS): Promise<Response> {
  const refusal = csrfRefusal(request);
  if (refusal) return refusal;

  const id = readSessionId(request);
  let identityHost: HostOutcome = "none";
  let deleted = true;
  if (id !== undefined) {
    identityHost = await endAtIdentityHost(id, hostLimitMs);
    deleted = deleteSession(id);
  }

  const response = NextResponse.json({ identityHost }, { status: deleted ? 200 : 503, headers: { "cache-control": "no-store" } });
  clearSessionCookie(response);
  // The last step of a sign-in, asked again within 5 minutes, would give the session it created.
  clearLoginCookie(response);
  return response;
}

function unconfirmed(reason: string): "unconfirmed" {
  console.error(`Sign-out: ${reason}.`);
  return "unconfirmed";
}

/** Tried once more when the store refuses, as when another container holds its lock. */
function deleteSession(id: string): boolean {
  for (let attempt = 0; attempt < 2; attempt++) {
    try {
      sessionStore().delete(id);
      return true;
    } catch {}
  }
  console.error("Sign-out: the session could not be deleted.");
  return false;
}

async function endAtIdentityHost(id: string, limitMs: number): Promise<HostOutcome> {
  let session: Session | undefined;
  try {
    session = sessionStore().read(id);
  } catch {
    return unconfirmed("the session could not be read");
  }
  if (!session) return unconfirmed("the cookie names no session any more");

  let timer: ReturnType<typeof setTimeout> | undefined;
  const limit = new Promise<HostOutcome>((resolve) => {
    timer = setTimeout(() => resolve(unconfirmed("the identity host was not done in time")), limitMs);
  });
  try {
    return await Promise.race([askIdentityHost(session, limitMs), limit]);
  } finally {
    clearTimeout(timer);
  }
}

/** Never throws: past the limit, nobody waits for it any more. */
async function askIdentityHost(session: Session, limitMs: number): Promise<HostOutcome> {
  // `freshSession` also says "ended" of a session that has disappeared from the store, which is not
  // the identity host's word: its refusal is read from its own answer.
  let refused = false;
  const tokens = (): TokenEndpoint => {
    const endpoint = tokenEndpoint();
    return {
      ...endpoint,
      refresh: async (refreshToken, scope) => {
        const answer = await endpoint.refresh(refreshToken, scope);
        if ("failure" in answer && answer.failure === "refused") refused = true;
        return answer;
      },
    };
  };

  try {
    // The identity host refuses a request that does not prove the browser's address (ADR-ARCH-086
    // decision 1): without what the proof takes, it is asked nothing, a refresh included.
    const config = readSignInConfig();
    const address = browserAddress();
    if (address === undefined) return unconfirmed("the browser's address is not known");
    const outcome = await freshSession(session, "identity", { store: sessionStore(), tokens, waitMs: limitMs });
    const token = typeof outcome === "string" ? undefined : outcome.session.data.identity;
    if (!token) return refused ? "ended" : unconfirmed("no token for the identity host");
    const { response } = await endCurrentSession({
      client: serverClients().identity,
      headers: { authorization: `Bearer ${token.value}`, [CLIENT_ADDRESS_HEADER]: clientAddressProof(config, address, token.value) },
      redirect: "error",
      signal: AbortSignal.timeout(limitMs),
    });
    if (response?.status === 204) return "ended";
    return unconfirmed(response ? `the identity host answered ${response.status}` : "no answer of the identity host");
  } catch (error) {
    if (refused) return "ended";
    return unconfirmed(error instanceof ServerConfigError ? error.message.replace(/\.$/, "") : "the identity host could not be asked");
  }
}
