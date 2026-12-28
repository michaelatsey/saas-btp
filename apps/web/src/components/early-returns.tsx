declare global {
  interface Window {
    /** Whether the person has come back to the tab since the names were last put away; undefined when nobody watched. */
    __returned?: boolean;
  }
}

// The same three events as `useReturn` (`hooks/use-return.ts`), from the first bytes of the page.
const WATCH = `(() => {
  const back = () => { window.__returned = true };
  window.__returned = false;
  document.addEventListener("visibilitychange", () => { if (document.visibilityState === "visible") back() });
  window.addEventListener("focus", back);
  window.addEventListener("pageshow", (event) => { if (event.persisted) back() });
})()`;

/**
 * Notes a return to the tab made while the application's own code is still loading, which may be long on a weak
 * network. In the page before anything that is read for a person.
 */
export function EarlyReturns() {
  return <script dangerouslySetInnerHTML={{ __html: WATCH }} />;
}

/** Whether a return may have been missed, and from now on none has. */
export function missedReturn(): boolean {
  const missed = window.__returned !== false;
  window.__returned = false;
  return missed;
}
