import { notFound } from "next/navigation";
import { type ReactNode, Suspense } from "react";

import { foundingPageIsOpen } from "@/server/data/found-company";

async function Gate({ children }: { children: ReactNode }) {
  if (!(await foundingPageIsOpen())) notFound();
  return children;
}

/** The founding page while the server's setting opens it. The proxy has already answered 404 otherwise: this holds for a request that skipped it. */
export function FoundingGate({ children }: { children: ReactNode }) {
  return (
    <Suspense>
      <Gate>{children}</Gate>
    </Suspense>
  );
}
