"use client";

import { usePathname, useRouter } from "next/navigation";
import { createContext, type ReactNode, useCallback, useContext, useEffect, useLayoutEffect, useMemo, useRef, useState, useTransition } from "react";
import { flushSync } from "react-dom";

import { DELAYS_MS, type Guard, guardReads, pauseInBrowser } from "./guarded-read";
import { useReturn } from "./hooks/use-return";

/** The first read that may show a name. What the page came with is read for 0: nobody knows what happened to the tab since. */
const FIRST_READ = 1;

/** Tries that failed in a row before the page says that the connection is missing. */
const TOLD_AFTER = 2;

type Fresh = {
  /** The page shown. A page the browser keeps hidden is another one. */
  path: string;
  /** What the names on screen must have been read for. */
  number: number;
  reading: boolean;
  unreachable: boolean;
  receive: (number: number) => void;
  readAgain: () => void;
};

const FreshContext = createContext<Fresh | undefined>(undefined);

function useFresh(): Fresh {
  const fresh = useContext(FreshContext);
  if (!fresh) throw new Error("FreshNames is missing above");
  return fresh;
}

/**
 * Lets the names of a company be shown only from a read made since the page was last arrived at. The layout
 * that holds them does not render again on navigation (ADR-ARCH-070 decision 3), and a tab left alone may be
 * returned to after another person has signed in. The page is therefore read again as soon as this code watches
 * the tab, whatever the account's state, and no name it came with is shown. A number goes up at each navigation,
 * each time the tab is left or returned to, and when an action ends the session; a read carries it
 * (`guarded-read.ts`), and the names come back with the one they were read for.
 */
export function FreshNames({ children }: { children: ReactNode }) {
  const router = useRouter();
  const path = usePathname();
  const [reading, startTransition] = useTransition();
  const [seen, setSeen] = useState({ path, number: FIRST_READ });
  const [received, receive] = useState(0);
  const [failures, setFailures] = useState(0);
  const present = useRef(FIRST_READ);
  const committed = useRef(path);
  const guard = useRef<Guard>(undefined);

  // While rendering, so that the very commit that shows another page is without the names.
  if (seen.path !== path) setSeen({ path, number: seen.number + 1 });

  useLayoutEffect(() => {
    committed.current = path;
  }, [path]);

  useLayoutEffect(() => {
    if (present.current === seen.number) return;
    present.current = seen.number;
    guard.current?.renew();
  }, [seen.number]);

  useLayoutEffect(() => {
    const own = window.fetch;
    const made = guardReads({
      fetch: (input, init) => own.call(window, input, init),
      origin: window.location.origin,
      path: () => committed.current,
      number: () => present.current,
      onFailures: setFailures,
      pause: pauseInBrowser,
    });
    guard.current = made;
    window.fetch = made.fetch;
    return () => {
      if (window.fetch === made.fetch) window.fetch = own;
    };
  }, []);

  // The read under way, if any, is already asked again with the present number.
  const ask = useCallback(() => {
    if (!guard.current?.underWay()) startTransition(() => router.refresh());
  }, [router]);

  /** Takes the names away before anything else is painted. */
  const withhold = useCallback(() => flushSync(() => setSeen((now) => ({ ...now, number: now.number + 1 }))), []);

  const readAgain = useCallback(() => {
    withhold();
    ask();
  }, [withhold, ask]);

  useReturn(withhold, readAgain);

  // On arriving on a page, the first one included: from here on every return is seen, by the effect above.
  useEffect(() => ask(), [path, ask]);

  // A navigation makes the router give up a read: the names would then never come.
  useEffect(() => {
    if (reading || received === seen.number) return;
    let tries = 0;
    let timer: ReturnType<typeof setTimeout>;
    const later = () => {
      timer = setTimeout(() => {
        if (document.visibilityState === "visible") ask();
        later();
      }, DELAYS_MS[Math.min(tries++, DELAYS_MS.length - 1)]);
    };
    later();
    return () => clearTimeout(timer);
  }, [reading, received, seen.number, ask]);

  const fresh = useMemo(
    () => ({ path, number: seen.number, reading, unreachable: failures >= TOLD_AFTER, receive, readAgain }),
    [path, seen.number, reading, failures, readAgain],
  );
  return <FreshContext value={fresh}>{children}</FreshContext>;
}

/** Whether what was read for `number` may be shown, on the page `path` when it is given. */
export function useIsFresh(number: number, path?: string): boolean {
  const fresh = useFresh();
  return fresh.number === number && (path === undefined || path === fresh.path);
}

export function useReadAgain() {
  const { reading, unreachable, readAgain } = useFresh();
  return { reading, unreachable, readAgain };
}

/** The number of the read that brought the page, whatever the account's state: without it the page is asked for again. */
export function ReadFor({ number }: { number: number }) {
  const { receive } = useFresh();
  useEffect(() => receive(number), [receive, number]);
  return null;
}
