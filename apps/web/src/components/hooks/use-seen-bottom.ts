import { useSyncExternalStore } from "react";

const same = () => () => undefined;

function subscribe(changed: () => void) {
  const viewport = window.visualViewport;
  viewport?.addEventListener("resize", changed);
  viewport?.addEventListener("scroll", changed);
  return () => {
    viewport?.removeEventListener("resize", changed);
    viewport?.removeEventListener("scroll", changed);
  };
}

/**
 * What the keyboard of a phone leaves to see, in pixels: its `height`, and how far its `bottom` is from that of the page's
 * own viewport, which not every browser makes smaller for the keyboard.
 */
export function useSeenBottom(watching: boolean): { height: number; bottom: number } {
  const wanted = watching ? subscribe : same;
  const height = useSyncExternalStore(wanted, () => window.visualViewport?.height ?? window.innerHeight, () => 0);
  const bottom = useSyncExternalStore(wanted, () => (window.visualViewport ? Math.max(0, document.documentElement.clientHeight - window.visualViewport.offsetTop - height) : 0), () => 0);
  return { height, bottom };
}
