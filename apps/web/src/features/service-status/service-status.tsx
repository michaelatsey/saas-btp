import { Suspense } from "react";

import { ApiStatus, ApiStatusPending } from "./api-status";

/** The service's state, at the page's foot: shown when it does not answer, told to a screen reader alone otherwise. */
export function ServiceStatus() {
  return (
    <section aria-label="État du service" tabIndex={-1} className="max-w-sm outline-none">
      <Suspense fallback={<ApiStatusPending />}>
        <ApiStatus />
      </Suspense>
    </section>
  );
}
