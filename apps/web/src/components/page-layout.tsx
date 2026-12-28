import type { ReactNode } from "react";

import { PRODUCT_NAME } from "@/lib/product";

// The layout the pages share, in the form of the identity host's sign-in pages, from which a person
// arrives here (ADR-ARCH-091): a fine line between the parts, two columns from 64rem and one below.

/** The whole page: its content, then the service's state at the foot. */
export function PageFrame({ children, foot }: { children: ReactNode; foot: ReactNode }) {
  return (
    <div className="flex flex-1 flex-col">
      {children}
      <footer className="border-t border-divider px-4 py-4 lg:px-16">{foot}</footer>
    </div>
  );
}

/** The product's name, the state of the person's account beside it, then what they can do with it. */
export function PageHeader({ status, children }: { status?: ReactNode; children?: ReactNode }) {
  return (
    <header className="flex flex-col gap-3 border-b border-divider px-4 py-4 lg:flex-row lg:flex-wrap lg:items-center lg:px-16">
      <div className="flex min-h-11 items-center justify-between gap-3 lg:contents">
        <p className="font-heading text-xl font-bold lg:mr-auto">{PRODUCT_NAME}</p>
        {status}
      </div>
      {children}
    </header>
  );
}

/**
 * The page's content: on a computer, the product's statement on the left and the step on the right; on
 * a phone, the step alone, after the statement for a person who has yet to learn what the product is.
 */
export function PageColumns({ introduces = false, children }: { introduces?: boolean; children: ReactNode }) {
  return (
    <main className="flex flex-1 flex-col lg:grid lg:grid-cols-2">
      <div className={`px-4 pt-8 lg:flex lg:flex-col lg:justify-center lg:border-r lg:border-divider lg:p-16 ${introduces ? "" : "hidden"}`}>
        <p className="max-w-120 text-xl">Suivez vos chantiers au même endroit : contrôles sécurité, non-conformités et actions à mener.</p>
      </div>
      <div className="flex w-full max-w-152 flex-col gap-4 px-4 py-8 text-lg lg:self-center lg:p-16">{children}</div>
    </main>
  );
}

/** The page's one title, short and strong; a script can bring the focus to it (./refresh-button.tsx). */
export function PageTitle({ children }: { children: ReactNode }) {
  return (
    <h1 tabIndex={-1} className="font-heading text-3xl font-bold wrap-anywhere outline-none">
      {children}
    </h1>
  );
}
