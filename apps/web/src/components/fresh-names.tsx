"use client";

import { usePathname, useRouter } from "next/navigation";
import { createContext, type ReactNode, useCallback, useContext, useEffect, useLayoutEffect, useMemo, useRef, useState, useTransition } from "react";
import { flushSync } from "react-dom";

import { EarlyReturns, missedReturn } from "./early-returns";
import { DELAYS_MS, type Guard, guardReads, pauseInBrowser } from "./guarded-read";
import { useReturn } from "./hooks/use-return";

/** Tries that failed in a row before the page says that the connection is missing. */
const TOLD_AFTER = 2;

type Fresh = {
  /** The page shown. A page the browser keeps hidden is another one. */
  path: string;
  /** What the names on screen must have been read for. */
  number: number;
  /** Whether returning to the tab is seen: until then, and in the server's HTML, no name is shown. */
  watching: boolean;
  reading: boolean;
  unreachable: boolean;
  watch: (watching: boolean) => void;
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
 * returned to after another person has signed in. A number goes up at each navigation, each time the tab is
 * left or returned to, and when an action ends the session; a read carries it (`guarded-read.ts`), and the
 * names come back with the one they were read for.
 */
export function FreshNames({ children }: { children: ReactNode }) {
  const router = useRouter();
  const path = usePathname();
  const [reading, startTransition] = useTransition();
  const [seen, setSeen] = useState({ path, number: 0 });
  const [received, receive] = useState(0);
  const [watching, setWatching] = useState(false);
  const [failures, setFailures] = useState(0);
  const present = useRef(0);
  const committed = useRef(path);
  const missed = useRef(false);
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
    if (!watching) return;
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
  }, [watching]);

  // What the page came with counts from here on, unless the person came back before this code could see it.
  const watch = useCallback((on: boolean) => {
    if (on && missedReturn()) {
      missed.current = true;
      setSeen((now) => ({ ...now, number: now.number + 1 }));
    }
    setWatching(on);
  }, []);

  // The read under way, if any, is already asked again with the present number.
  const ask = useCallback(() => {
    if (!guard.current?.underWay()) startTransition(() => router.refresh());
  }, [router]);

  /** Takes the names away before anything else is painted. */
  const withhold = useCallback(() => flushSync(() => setSeen((now) => ({ ...now, number: now.number + 1 }))), []);

  const readAgain = useCallback(() => {
    missedReturn();
    withhold();
    ask();
  }, [withhold, ask]);

  useEffect(() => {
    if (!watching || !missed.current) return;
    missed.current = false;
    ask();
  }, [watching, ask]);

  useReturn(watching, withhold, readAgain);

  const shownPath = useRef(path);
  useEffect(() => {
    if (shownPath.current === path) return;
    shownPath.current = path;
    if (watching) ask();
  }, [path, watching, ask]);

  // A navigation makes the router give up a read: the names would then never come.
  useEffect(() => {
    if (!watching || reading || received === seen.number) return;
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
  }, [watching, reading, received, seen.number, ask]);

  const fresh = useMemo(
    () => ({ path, number: seen.number, watching, reading, unreachable: failures >= TOLD_AFTER, watch, receive, readAgain }),
    [path, seen.number, watching, reading, failures, watch, readAgain],
  );
  return (
    <FreshContext value={fresh}>
      <EarlyReturns />
      {children}
    </FreshContext>
  );
}

/** Whether what was read for `number` may be shown, on the page `path` when it is given. */
export function useIsFresh(number: number, path?: string): boolean {
  const fresh = useFresh();
  return fresh.watching && fresh.number === number && (path === undefined || path === fresh.path);
}

export function useReadAgain() {
  const { reading, unreachable, readAgain } = useFresh();
  return { reading, unreachable, readAgain };
}

/** While `watching`, returning to the tab and going to another page withhold the names until they are read again. */
export function useWatchedNames(watching: boolean) {
  const { watch } = useFresh();
  useLayoutEffect(() => {
    watch(watching);
    return () => watch(false);
  }, [watch, watching]);
}

/** The number of the read that brought what is beside it, whatever it brought. */
export function ReadFor({ number }: { number: number }) {
  const { receive } = useFresh();
  useEffect(() => receive(number), [receive, number]);
  return null;
}
