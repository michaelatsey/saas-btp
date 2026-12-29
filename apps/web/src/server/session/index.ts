import "server-only";

import { mkdirSync } from "node:fs";
import { dirname } from "node:path";

import { readServerConfig } from "../config";
import { openSessionStore, type SessionStore } from "./store";

export type { Session, SessionData, SessionStore } from "./store";

// One store per server process, opened on first use on the configured file (ADR-ARCH-064). The
// old and the new container of a rolling update each open their own on the same file.
let store: { path: string; store: SessionStore } | undefined;

/** `waitMs`: what is left to wait for the other container's lock, when this call is the one that opens the store. */
export function sessionStore(waitMs?: () => number): SessionStore {
  const path = readServerConfig().sessionDatabasePath;
  if (store?.path !== path) {
    // Forget the former store before opening the new one: an open that fails leaves none behind,
    // and the next call tries again.
    closeSessionStore();
    mkdirSync(dirname(path), { recursive: true });
    store = { path, store: openSessionStore(path, { waitMs }) };
  }
  return store.store;
}

/** Closes the process's store; the next `sessionStore()` opens it again. */
export function closeSessionStore(): void {
  store?.store.close();
  store = undefined;
}
