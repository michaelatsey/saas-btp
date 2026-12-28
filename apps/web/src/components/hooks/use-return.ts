import { useEffect, useRef } from "react";

/**
 * Tells that the person comes back to the tab: it is visible again, its window has the focus again, or the
 * browser's history restores the page. `onLeave` tells that nobody sees it any more, so that the first image
 * on return is already without what must not be shown. Losing the focus alone is not leaving.
 */
export function useReturn(watching: boolean, onLeave: () => void, onReturn: () => void) {
  const told = useRef({ onLeave, onReturn });
  useEffect(() => {
    told.current = { onLeave, onReturn };
  });
  useEffect(() => {
    if (!watching) return;
    const visibility = () => (document.visibilityState === "visible" ? told.current.onReturn() : told.current.onLeave());
    const focus = () => told.current.onReturn();
    const hidden = () => told.current.onLeave();
    const shown = (event: PageTransitionEvent) => event.persisted && told.current.onReturn();
    document.addEventListener("visibilitychange", visibility);
    window.addEventListener("focus", focus);
    window.addEventListener("pagehide", hidden);
    window.addEventListener("pageshow", shown);
    return () => {
      document.removeEventListener("visibilitychange", visibility);
      window.removeEventListener("focus", focus);
      window.removeEventListener("pagehide", hidden);
      window.removeEventListener("pageshow", shown);
    };
  }, [watching]);
}
