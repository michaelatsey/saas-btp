import "server-only";

import { randomUUID } from "node:crypto";

import type { Session, SessionStore } from "../session/store";
import type { Grant, GrantFailure, TokenEndpoint } from "./token-endpoint";

// The refreshes of a session (ADR-ARCH-059 decision 6): one at a time on the session's single chain
// of refresh tokens, since the identity host ends a session whose refresh token is used again more
// than 30 s after its first use (ADR-ARCH-044 decision 3). The lease is in the store, which the two
// containers of a rolling update share (ADR-ARCH-064, Consequences).
//
// Only a refused refresh ends the BFF's session. A fault of the BFF or of the identity host keeps
// it, with one case left: when no answer comes twice, or the new tokens cannot be written, the
// store keeps a refresh token that may have served, and using it after those 30 s ends the session.

/** Shorter than the identity host's 30 s: a retry sent under the lease is within them. */
export const LEASE_MS = 25_000;

/** A token this close to its expiry is refreshed: it must still be valid when the host reads it. */
const MARGIN_MS = 30_000;
const POLL_MS = 50;
const WAIT_MS = 20_000;

/** The session, with a usable token for the target; `ended`: the person signs in again. */
export type RefreshOutcome = { session: Session } | "ended" | "unavailable";

export type RefreshDependencies = {
  store: SessionStore;
  /** Called only when a refresh is needed: it reads settings that nothing else needs. */
  tokens: () => TokenEndpoint;
  now?: () => number;
  /** How long to wait for another holder's lease. */
  waitMs?: number;
};

export async function freshSession(session: Session, target: "api" | "identity", deps: RefreshDependencies): Promise<RefreshOutcome> {
  // A refresh made ahead of the expiry may fail while the token still serves, unless it was refused:
  // the session is over then, even when it cannot be deleted.
  let refused = false;
  const onRefused = () => {
    refused = true;
  };
  const stillServes = () => !refused && (session.data[target]?.expiresAt ?? 0) > (deps.now ?? Date.now)();
  try {
    const outcome = await refreshed(session, target, deps, onRefused);
    return outcome === "unavailable" && stillServes() ? { session } : outcome;
  } catch (error) {
    if (stillServes()) return { session };
    throw error;
  }
}

async function refreshed(
  session: Session,
  target: "api" | "identity",
  deps: RefreshDependencies,
  onRefused: () => void,
): Promise<RefreshOutcome> {
  const { store, now = Date.now, waitMs = WAIT_MS } = deps;
  const usable = (candidate: Session) => (candidate.data[target]?.expiresAt ?? 0) > now() + MARGIN_MS;
  if (usable(session)) return { session };

  const tokens = deps.tokens();
  const holder = randomUUID();
  const waitUntil = performance.now() + waitMs;
  while (!store.acquireLease(session.id, holder, LEASE_MS)) {
    // The holder may have obtained the token, or ended the session.
    const current = store.read(session.id);
    if (!current) return "ended";
    if (usable(current)) return { session: current };
    if (performance.now() >= waitUntil) return "unavailable";
    await new Promise((resolve) => setTimeout(resolve, POLL_MS));
  }

  try {
    // Read again under the lease: the previous holder rotated the refresh token.
    const current = store.read(session.id);
    if (!current) return "ended";
    if (usable(current)) return { session: current };
    const { refreshToken } = current.data;
    if (refreshToken === undefined) return "ended";

    const scope = target === "identity" ? "identity" : undefined;
    const { answer } = await askedAgainWhenLost(
      () => tokens.refresh(refreshToken, scope),
      () => store.holdsLease(session.id, holder),
    );

    if ("failure" in answer) {
      if (answer.failure === "refused") {
        onRefused();
        if (twice(() => store.deleteHeld(session.id, holder))) return "ended";
      }
    } else {
      const data = { ...current.data, [target]: answer.accessToken, refreshToken: answer.refreshToken ?? refreshToken };
      // The identity host has rotated the refresh token, and only this write keeps the new one.
      if (twice(() => store.completeRefresh(session.id, holder, data))) return { session: { ...current, data } };
    }
    // Refused or granted after another holder took the lease over, or failed: what the store holds now.
    const latest = store.read(session.id);
    if (!latest) return "ended";
    return usable(latest) ? { session: latest } : "unavailable";
  } finally {
    // Changes nothing once the refresh is written, the session deleted, or the lease taken over. A
    // release that fails is not an error: the lease expires.
    try {
      store.releaseLease(session.id, holder);
    } catch {}
  }
}

/** How long a founding waits for the lease (ADR-ARCH-090 point 6). */
const FOUNDING_WAIT_MS = 5000;

/**
 * The session with the token this very call obtained, and when, on the monotonic clock, the refresh that
 * was answered was sent. `unavailable`: why there is none, in fixed words for the log.
 */
export type FoundingRefresh = { session: Session; askedAt: number } | "ended" | { unavailable: string };

export type FoundingRefreshDependencies = Pick<RefreshDependencies, "store" | "tokens"> & {
  /** The process's monotonic clock, in milliseconds. */
  monotonic: () => number;
  /** Whether what the token is for can still be sent: asked before each try for the lease, and last before each refresh. */
  stillWanted: () => boolean;
  /** How long the store may be waited for now, within what is left to the request: asked again before each of its calls. */
  storeWaitMs: () => number;
};

/**
 * The founding's own rule (ADR-ARCH-090 point 6): always a refresh for the API, whatever token the session
 * holds, and never a token that another request obtained, since its age would not be known. The new tokens
 * are written while the lease lives or not at all, and nothing falls back to an older one. They are written even
 * when it is too late to send anything: the identity host has rotated the refresh token.
 */
export async function refreshForFounding(session: Session, deps: FoundingRefreshDependencies): Promise<FoundingRefresh> {
  const { store, monotonic, stillWanted, storeWaitMs } = deps;
  const tokens = deps.tokens();
  const holder = randomUUID();
  const waitUntil = monotonic() + FOUNDING_WAIT_MS;
  const endedOr = (unavailable: string): FoundingRefresh => (store.read(session.id, storeWaitMs()) ? { unavailable } : "ended");
  const tooOld: FoundingRefresh = { unavailable: "the request arrived too long ago" };
  const left = () => waitUntil - monotonic();
  let obtained = false;
  try {
    while (!obtained) {
      if (left() <= 0) return endedOr("the session's lease was not obtained in time");
      if (!stillWanted()) return tooOld;
      // The store's own wait for the file's lock counts too.
      obtained = store.acquireLease(session.id, holder, LEASE_MS, Math.min(left(), storeWaitMs()));
      if (obtained) break;
      if (!store.read(session.id, storeWaitMs())) return "ended";
      await new Promise((resolve) => setTimeout(resolve, Math.min(POLL_MS, Math.max(0, left()))));
    }
    // One that comes too late starts no refresh.
    if (left() <= 0) return endedOr("the session's lease was not obtained in time");

    // Read under the lease: the previous holder rotated the refresh token.
    const current = store.read(session.id, storeWaitMs());
    const refreshToken = current?.data.refreshToken;
    if (!current || refreshToken === undefined) return "ended";

    // Last, since the read can wait: a refresh that begins in time leaves some for the write of its tokens.
    if (!stillWanted()) return tooOld;
    const { answer, askedAt } = await askedAgainWhenLost(
      () => tokens.refresh(refreshToken),
      () => store.holdsLease(session.id, holder, storeWaitMs()) && stillWanted(),
      monotonic,
    );
    if ("failure" in answer) {
      if (answer.failure !== "refused") return { unavailable: "the refresh failed" };
      let deleted = true;
      try {
        deleted = twice(() => store.deleteHeld(session.id, holder, storeWaitMs()));
      } catch {
        // Over all the same: its next refresh is refused too.
        console.error("Founding: the session, refused by the identity host, could not be deleted.");
      }
      return deleted ? "ended" : endedOr("the session's lease was lost");
    }

    const data = { ...current.data, api: answer.accessToken, refreshToken: answer.refreshToken ?? refreshToken };
    let written: boolean;
    try {
      written = twice(() => store.completeLiveRefresh(session.id, holder, data, storeWaitMs()));
    } catch {
      return { unavailable: "the new tokens could not be written" };
    }
    return written ? { session: { ...current, data }, askedAt } : endedOr("the session's lease was lost");
  } finally {
    // As above: changes nothing once the lease is given back or taken over, and never fails the request.
    try {
      if (obtained) store.releaseLease(session.id, holder, storeWaitMs());
    } catch {}
  }
}

/**
 * A refresh, sent once more when its answer is lost, and when the one that was answered was sent. The
 * identity host may have rotated the token before its answer was lost: within its 30 s, the same token still
 * serves. Only while `mayAskAgain`: never past the lease, when it could end the session.
 */
async function askedAgainWhenLost(
  ask: () => Promise<Grant | GrantFailure>,
  mayAskAgain: () => boolean,
  monotonic: () => number = () => performance.now(),
): Promise<{ answer: Grant | GrantFailure; askedAt: number }> {
  let askedAt = monotonic();
  let answer = await ask();
  if ("failure" in answer && answer.failure === "lost" && mayAskAgain()) {
    askedAt = monotonic();
    answer = await ask();
  }
  return { answer, askedAt };
}

/** A write of the store, tried again once when it fails. */
function twice(write: () => boolean): boolean {
  try {
    return write();
  } catch {
    return write();
  }
}
