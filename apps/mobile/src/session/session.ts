import { AuthRequest } from "expo-auth-session";
import { CryptoDigestAlgorithm, CryptoEncoding, digestStringAsync, getRandomValues } from "expo-crypto";
import { openAuthSessionAsync } from "expo-web-browser";
import { AppState, Linking } from "react-native";

import type { RuntimeConfig } from "@/config/runtime-config";

import { isConnected as deviceIsConnected } from "./connection";
import { type AccessToken, createRecords, type PendingSignIn, type SecretStore, type SessionRecord } from "./records";
import { isSignInReturn } from "./sign-in-return";
import { CLIENT_ID, createTokenEndpoint, type Grant, SCOPES } from "./token-endpoint";

// The person's session on this device (ADR-ARCH-059 decision 5, BP-002 contract.md §6): the sign-in
// through the identity host's pages, in Custom Tabs, its return by App Link (ADR-ARCH-088), and the
// refreshes.
//
// Everything that reads or changes the records runs in one queue. So the refreshes are made one at a
// time on the session's single chain: the identity host ends a session whose refresh token is used
// again more than 30 s after its first use (ADR-ARCH-044 decision 3). Only a refused refresh ends the
// session here; a fault of the network or of the host keeps it. One case is left: when no answer comes
// twice, or the application ends before the new tokens could be written, the device holds a refresh
// token that may have served. It is sent at the next need, since nothing tells whether it did.

/** How long a sign-in may take, its pages included; the web application gives it the same time. */
const PENDING_MS = 60 * 60_000;
/** Requests kept at once: a page left open still completes after the person started again. */
const PENDING_KEPT = 5;
/** A token this close to its expiry is refreshed: it must still be valid when the host reads it. */
const MARGIN_MS = 30_000;
/** Past it, a lost refresh is not asked again at once: the 30 s could be over when the host reads it. */
const RETRY_BUDGET_MS = 15_000;
/** Android can bring the application back before it gives it the link. */
const GRACE_MS = 1_000;

/** Why a sign-in did not go through, or is needed again. */
export type SignInProblem = "offline" | "closed" | "unopened" | "stale" | "failed" | "ended" | "unavailable";
export type SignInState = "idle" | "busy" | SignInProblem;
export type SessionView = {
  account: "loading" | "signed-in" | "signed-out";
  signIn: SignInState;
  /** How many returns ended on a problem: each one is to be shown to the person. */
  returns: number;
};
export type Target = "api" | "identity";
export type AccessTokenAnswer = { token: string } | { none: "signed-out" | "unavailable" };

export type Session = {
  view: () => SessionView;
  subscribe: (watcher: () => void) => () => void;
  signIn: () => Promise<void>;
  handleReturn: (url: string) => Promise<void>;
  /** The person leaves the sign-in screen: forgets its problem, the one a sign-in under way ends on included. */
  dismiss: () => void;
  accessToken: (target: Target) => Promise<AccessTokenAnswer>;
  /** The identity host's token, for a request about to leave; throws when there is none, or no connection. */
  identityToken: () => Promise<string>;
  /** Writes the tokens that could not be written, if any. */
  save: () => Promise<void>;
  /** Reads the session and listens to the application's links; gives what stops it. */
  start: () => () => void;
};

export type SessionDependencies = {
  config: Pick<RuntimeConfig, "identityBaseUrl" | "signInReturnUrl">;
  store?: SecretStore;
  fetch?: typeof fetch;
  /** Opens the sign-in pages; settles once the person is back in the application. */
  openPage?: (url: string, returnUrl: string) => Promise<unknown>;
  isConnected?: () => Promise<boolean>;
  now?: () => number;
  graceMs?: number;
};

const randomState = () => Array.from(getRandomValues(new Uint8Array(32)), (byte) => byte.toString(16).padStart(2, "0")).join("");

export function createSession({
  config: { identityBaseUrl, signInReturnUrl: returnUrl },
  store,
  fetch: send,
  openPage = openAuthSessionAsync,
  isConnected = deviceIsConnected,
  now = Date.now,
  graceMs = GRACE_MS,
}: SessionDependencies): Session {
  const records = createRecords(store);
  const tokens = createTokenEndpoint({ identityBaseUrl, fetch: send });
  const watchers = new Set<() => void>();

  let view: SessionView = { account: "loading", signIn: "idle", returns: 0 };
  let record: SessionRecord | null = null;
  let unsaved = false;
  let loaded = false;
  let left = false;
  let lastReturn: string | undefined;
  let returnsTaken = 0;
  let queue: Promise<unknown> = Promise.resolve();

  function show(change: Partial<SessionView>) {
    view = { ...view, ...change };
    watchers.forEach((watcher) => watcher());
  }

  /** Reads the records, once. A store that cannot be read is read again at the next step. */
  async function load() {
    if (loaded) return;
    try {
      const kept = await records.readSession();
      // A development build can be started with another host's address: no token leaves for it.
      record = kept?.host === identityBaseUrl ? kept : null;
      loaded = true;
    } catch {
      console.warn("The session could not be read from the secure store.");
    }
    show({ account: record ? "signed-in" : "signed-out" });
    if (loaded) await tidy().catch(() => undefined);
  }

  const isFresh = ({ host, startedAt }: PendingSignIn) => host === identityBaseUrl && Math.abs(now() - startedAt) <= PENDING_MS;

  /** Deletes the requests that can serve no more, and their verifiers. */
  async function tidy() {
    const pending = await records.readPending();
    const kept = record ? [] : pending.filter(isFresh);
    if (kept.length < pending.length) await records.writePending(kept);
  }

  /** Runs a step after every step asked before it, the records read first. */
  function inTurn<T>(step: () => Promise<T>): Promise<T> {
    const result = queue.then(async () => {
      await load();
      return step();
    });
    queue = result.catch(() => undefined);
    return result;
  }

  async function write() {
    if (!record || !unsaved) return;
    try {
      await records.writeSession(record);
      unsaved = false;
    } catch {
      // The tokens serve from memory until a later write succeeds.
      console.warn("The session could not be written to the secure store.");
    }
  }

  async function keep(grant: Grant, target: Target, askedAt: number) {
    const token: AccessToken = { value: grant.accessToken, obtainedAt: askedAt, expiresAt: askedAt + grant.expiresInMs };
    record = { ...record, host: identityBaseUrl, [target]: token, refreshToken: grant.refreshToken };
    loaded = true;
    unsaved = true;
    await write();
  }

  // --- Signing in

  /** Opens the sign-in pages. Gives what went wrong, "idle" for a person signed in meanwhile, or undefined once they are back. */
  async function openPages(address: string): Promise<SignInProblem | "idle" | undefined> {
    if (!(await isConnected())) return "offline";
    const request = new AuthRequest({ clientId: CLIENT_ID, redirectUri: address, scopes: SCOPES, state: randomState() });
    const url = await request.makeAuthUrlAsync({ authorizationEndpoint: `${identityBaseUrl}/connect/authorize` });
    const verifier = request.codeVerifier;
    if (!verifier) return "failed";
    // Kept before the page opens: the application can end while it is open (ADR-ARCH-088).
    const kept = await inTurn(async () => {
      // The return of an earlier page can have come since.
      if (record) return false;
      const earlier = (await records.readPending()).filter(isFresh);
      await records.writePending([...earlier, { host: identityBaseUrl, state: request.state, verifier, startedAt: now() }].slice(-PENDING_KEPT));
      return true;
    });
    if (!kept) return "idle";
    // The connection can have gone since the first check.
    if (!(await isConnected())) return "offline";
    try {
      await openPage(url, address);
      return undefined;
    } catch {
      console.warn("The sign-in page could not be opened.");
      return "unopened";
    }
  }

  async function signIn() {
    if (view.signIn === "busy") return;
    left = false;
    show({ signIn: "busy" });
    // After the records are read: a person already signed in has nothing to sign in to.
    await inTurn(async () => undefined);
    if (record) return show({ signIn: "idle" });
    if (!returnUrl) return show({ signIn: "unavailable" });
    const taken = returnsTaken;
    const problem = await openPages(returnUrl).catch((): SignInProblem => {
      console.warn("The sign-in could not be started: its request could not be kept in the secure store.");
      return "failed";
    });
    if (!problem) await new Promise((resolve) => setTimeout(resolve, graceMs));
    // A return taken since says how the sign-in ended. Without one, the person left the page; the
    // request is kept, so a return that comes later still completes.
    if (taken === returnsTaken) show({ signIn: left ? "idle" : (problem ?? "closed") });
  }

  /** The end of a sign-in, from its return: undefined when the person is signed in. */
  async function complete(url: string, address: string): Promise<SignInProblem | undefined> {
    if (record) return undefined;
    const pending = await records.readPending();
    const request = pending.find(({ state }) => readReturn(url, address, state).error !== "state_mismatch");
    // Any application can open this address: another state leaves the requests to their own returns.
    if (!request) return "stale";
    const others = pending.filter((each) => each !== request);
    if (!isFresh(request)) {
      await records.writePending(others);
      return "stale";
    }
    const { params, error } = readReturn(url, address, request.state);
    // Before the code is sent, so that it is sent once; when it cannot be deleted, the code is not sent.
    await records.writePending(others);
    if (error || !params.code) return "failed";
    // Last before the code leaves. Without a connection it never does: the person starts again.
    if (!(await isConnected())) return "offline";
    const askedAt = now();
    const answer = await tokens.exchange(params.code, request.verifier, address);
    if ("failure" in answer) return "failed";
    await keep(answer.grant, "api", askedAt);
    await tidy().catch(() => undefined);
    return undefined;
  }

  /**
   * Android gives the opening link again to an application restarted from its recent tasks. Its outcome
   * has been told: it is "idle", for a person signed out since too.
   */
  async function completeOnce(url: string, address: string): Promise<SignInProblem | "idle" | undefined> {
    const digest = await digestStringAsync(CryptoDigestAlgorithm.SHA256, url, { encoding: CryptoEncoding.HEX });
    if (!record && (await records.readHandled().catch(() => null)) === digest) return "idle";
    const problem = await complete(url, address);
    await records.writeHandled(digest).catch(() => undefined);
    return problem;
  }

  async function handleReturn(url: string) {
    if (!returnUrl || !isSignInReturn(url, returnUrl) || url === lastReturn) return;
    lastReturn = url;
    returnsTaken++;
    show({ signIn: "busy" });
    const problem = await inTurn(() => completeOnce(url, returnUrl)).catch((): SignInProblem => {
      console.warn("The sign-in could not be completed: its request could not be read or deleted in the secure store.");
      return "failed";
    });
    if (problem === "idle") show({ signIn: "idle" });
    else if (problem) show({ signIn: problem, returns: view.returns + 1 });
    else show({ account: "signed-in", signIn: "idle" });
  }

  // --- The tokens

  /** The token is valid for `margin` more; a clock set back before it was obtained says nothing. */
  const serving = (token: AccessToken | undefined, margin: number): string | undefined =>
    token && now() >= token.obtainedAt && now() + margin < token.expiresAt ? token.value : undefined;

  async function refreshed(target: Target): Promise<AccessTokenAnswer> {
    if (!record) return { none: loaded ? "signed-out" : "unavailable" };
    await write();
    const kept = record[target];
    const usable = serving(kept, MARGIN_MS);
    if (usable) return { token: usable };
    // A refresh made ahead of the expiry may fail while the token still serves.
    const otherwise = (): AccessTokenAnswer => {
      const last = serving(kept, 0);
      return last ? { token: last } : { none: "unavailable" };
    };
    if (!(await isConnected())) return otherwise();

    const { refreshToken } = record;
    let askedAt = now();
    let answer = await tokens.refresh(refreshToken, target);
    if ("failure" in answer && answer.failure === "lost") {
      // The host may have rotated the token before its answer was lost: the same one still serves, for 30 s.
      const connected = await isConnected();
      const elapsed = now() - askedAt;
      if (connected && elapsed >= 0 && elapsed < RETRY_BUDGET_MS) {
        askedAt = now();
        answer = await tokens.refresh(refreshToken, target);
      }
    }
    if ("grant" in answer) {
      await keep(answer.grant, target, askedAt);
      return { token: answer.grant.accessToken };
    }
    if (answer.failure !== "refused") return otherwise();
    record = null;
    unsaved = false;
    show({ account: "signed-out", signIn: "ended" });
    // A record that cannot be deleted holds a token the host refuses: it ends the same way next time.
    await records.deleteSession().catch(() => undefined);
    return { none: "signed-out" };
  }

  const accessToken = (target: Target) => inTurn(() => refreshed(target));

  return {
    view: () => view,
    subscribe(watcher) {
      watchers.add(watcher);
      return () => watchers.delete(watcher);
    },
    signIn,
    handleReturn,
    dismiss() {
      left = true;
      if (view.signIn !== "busy" && view.signIn !== "idle") show({ signIn: "idle" });
    },
    accessToken,
    async identityToken() {
      const answer = await accessToken("identity");
      if ("none" in answer) throw new Error(`No token for the identity host: ${answer.none}.`);
      // A kept token serves offline, a request does not leave (BP-002 contract.md §8).
      if (!(await isConnected())) throw new Error("No connection: nothing is sent to the identity host.");
      return answer.token;
    },
    save: () => inTurn(write),
    start() {
      void inTurn(async () => undefined);
      void Linking.getInitialURL().then(
        (url) => (url ? handleReturn(url) : undefined),
        () => undefined,
      );
      const links = Linking.addEventListener("url", ({ url }) => void handleReturn(url));
      const states = AppState.addEventListener("change", (state) => {
        // Back in front, a session that could not be read is read again.
        if (state === "background" || state === "active") void inTurn(write);
      });
      return () => {
        links.remove();
        states.remove();
      };
    },
  };
}

/** A return read by expo-auth-session against the request's state, which it checks before anything else. */
function readReturn(url: string, address: string, state: string): { params: Record<string, string>; error?: string } {
  const result = new AuthRequest({ clientId: CLIENT_ID, redirectUri: address, state }).parseReturnUrl(url);
  if (result.type !== "success" && result.type !== "error") return { params: {}, error: "state_mismatch" };
  return { params: result.params, ...(result.error && { error: result.error.code }) };
}
