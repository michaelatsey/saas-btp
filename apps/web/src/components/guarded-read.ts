import { PAGE_READ_HEADER } from "@/lib/page-read";

// A read of the page that is already shown, asked by the router (`router.refresh()`). When such a request
// fails, or is answered by a gateway in the application's place, Next.js leaves the page for the address
// itself (fetch-server-response.js): the open menus, the focus and what is on screen would be lost. The
// router therefore gets an answer only once it is whole and usable, and the request is made again until then.

/** Before the next try, by the number of tries that failed in a row; the last one for all that follow. */
export const DELAYS_MS = [1000, 2000, 3000];

/** Past it, a try is given up: above the time the server gives its own reads. */
const TRY_LIMIT_MS = 30_000;

type Options = {
  fetch: typeof fetch;
  /** The page shown, which the address may be ahead of (going back), and the number a read must carry now. */
  origin: string;
  path: () => string;
  number: () => number;
  /** How many tries in a row have failed; 0 once one succeeds. */
  onFailures: (failures: number) => void;
  /** Waits `ms`, or less when it is worth trying before, or when `signal` is aborted. */
  pause: (ms: number, signal: AbortSignal) => Promise<void>;
};

export type Guard = {
  fetch: typeof fetch;
  /** A read under way is asked again at once, with the present number. */
  renew: () => void;
  /** Whether the page shown is being read. */
  underWay: () => boolean;
};

/** A whole answer that the router can use, or undefined when it is worth asking again. */
async function usable(response: Response): Promise<Response | undefined> {
  // Not the application's: something on the way answered in its place.
  if (!response.headers.get("content-type")?.startsWith("text/x-component")) return undefined;
  // The application's own word that the page is no longer there: the router does what it does of that.
  if (response.status !== 200 && response.status !== 404) return undefined;
  // Read from a copy: a body cut short fails here, and not in the router.
  await response.clone().arrayBuffer();
  return response;
}

export function guardReads({ fetch: send, origin, path, number, onFailures, pause }: Options): Guard {
  const reads = new Set<{ path: string; attempt: AbortController; again: boolean }>();

  function renew() {
    for (const one of reads) {
      one.again = true;
      one.attempt.abort();
    }
  }

  /** The address asked by the router for a page, or undefined for any other request, which is left alone. */
  function pageOf(input: RequestInfo | URL, init?: RequestInit): string | undefined {
    if (input instanceof Request || (init?.method ?? "GET") !== "GET") return undefined;
    const headers = new Headers(init?.headers);
    if (!headers.has("rsc") || headers.has("next-router-prefetch") || headers.has("next-router-segment-prefetch")) return undefined;
    const url = new URL(input, origin);
    return url.origin === origin ? url.pathname : undefined;
  }

  async function read(address: string, input: RequestInfo | URL, init?: RequestInit): Promise<Response> {
    const current = { path: address, attempt: new AbortController(), again: false };
    reads.add(current);
    try {
      for (let failures = 0; ; ) {
        const attempt = (current.attempt = new AbortController());
        current.again = false;
        const carried = number();
        const headers = new Headers(init?.headers);
        headers.set(PAGE_READ_HEADER, String(carried));
        const limit = setTimeout(() => attempt.abort(), TRY_LIMIT_MS);
        const answer = await send(input, { ...init, headers: Object.fromEntries(headers), signal: attempt.signal })
          .then(usable)
          .catch(() => undefined);
        clearTimeout(limit);
        // Someone came back, or went elsewhere, since it was asked: it proves nothing any more.
        if (number() !== carried) continue;
        if (answer) {
          onFailures(0);
          return answer;
        }
        if (current.again) continue;
        failures += 1;
        onFailures(failures);
        const wait = (current.attempt = new AbortController());
        await pause(DELAYS_MS[Math.min(failures, DELAYS_MS.length) - 1], wait.signal);
      }
    } finally {
      reads.delete(current);
    }
  }

  return {
    fetch: (input, init) => {
      const address = pageOf(input, init);
      if (address === undefined) return send(input, init);
      if (address === path()) return read(address, input, init);
      // Another page is opened. It keeps the layout, so the router shows it once the layout's own read has come:
      // one that is held, or that waits before its next try, must not keep the person on this page.
      renew();
      return send(input, init);
    },
    renew,
    underWay: () => [...reads].some((one) => one.path === path()),
  };
}

/** Waits `ms`, or until the network is back; then until someone can see the tab. */
export async function pauseInBrowser(ms: number, signal: AbortSignal): Promise<void> {
  const until = (target: EventTarget, event: string, done: () => boolean, limit?: number) =>
    new Promise<void>((resolve) => {
      const check = () => {
        if (!done() && !signal.aborted) return;
        clearTimeout(timer);
        target.removeEventListener(event, check);
        signal.removeEventListener("abort", check);
        resolve();
      };
      const timer = limit === undefined ? undefined : setTimeout(() => { done = () => true; check(); }, limit);
      target.addEventListener(event, check);
      signal.addEventListener("abort", check);
      if (limit === undefined || signal.aborted) check();
    });
  await until(window, "online", () => navigator.onLine, ms);
  await until(document, "visibilitychange", () => document.visibilityState === "visible");
}
