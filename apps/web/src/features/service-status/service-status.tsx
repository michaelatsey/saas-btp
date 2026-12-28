import { Suspense } from "react";

import { ApiStatus, ApiStatusPending } from "./api-status";

/** The service's state, at the page's foot: a word when all is well, a message when it does not answer. */
export function ServiceStatus() {
  return (
    <section aria-label="État du service" tabIndex={-1} className="flex max-w-152 flex-col gap-3 outline-none">
      <Suspense fallback={<ApiStatusPending />}>
        <ApiStatus />
      </Suspense>
    </section>
  );
}
