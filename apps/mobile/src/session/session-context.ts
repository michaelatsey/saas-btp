import { createContext, useContext, useSyncExternalStore } from "react";

import type { Session, SessionView } from "./session";

/** The person's session, provided by src/app/_layout.tsx; null only outside it. */
export const SessionContext = createContext<Session | null>(null);

export function useSession(): { session: Session; view: SessionView } {
  const session = useContext(SessionContext);
  if (!session) throw new Error("useSession: no SessionContext above this component (src/app/_layout.tsx).");
  return { session, view: useSessionView(session) };
}

/** The session's state, drawn again at each change. */
export function useSessionView(session: Session): SessionView {
  return useSyncExternalStore(session.subscribe, session.view, session.view);
}
