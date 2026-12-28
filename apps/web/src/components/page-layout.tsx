import type { ReactNode } from "react";

import { PRODUCT_NAME, STATEMENT } from "@/lib/product";

// The layout every page shares with the identity host's (ADR-ARCH-092, design/README.md): the header, then
// two columns from 64rem, the statement and the step, and the step alone below. A change here is a change
// of `PageView` and `PageStylesheet` too: e2e/hosts-alike.spec.ts measures both.

/** What is centred on the page, at most 1024px wide, between the page's margins. */
const CONTENT = "mx-auto w-full max-w-5xl";
const MARGINS = "px-5 lg:px-10";

/** The whole page: its content, then its foot. */
export function PageFrame({ children, foot }: { children: ReactNode; foot?: ReactNode }) {
  return (
    <div className="flex flex-1 flex-col">
      {children}
      {foot && (
        <footer className={`${MARGINS} has-data-status-message:border-t has-data-status-message:border-divider has-data-status-message:py-5`}>
          <div className={CONTENT}>{foot}</div>
        </footer>
      )}
    </div>
  );
}

/** The product's mark, provisional until the logo is decided (ADR-ARCH-063 decision 7). */
function Mark() {
  return (
    <svg data-mark="" viewBox="0 0 20 20" width="20" height="20" aria-hidden="true" className="shrink-0 fill-foreground">
      <rect x="1" y="11" width="4" height="8" rx="1" />
      <rect x="8" y="6" width="4" height="13" rx="1" />
      <rect x="15" y="1" width="4" height="18" rx="1" className="fill-brand" />
    </svg>
  );
}

/** The mark and the product's name, the account beside them, and under the line what the account's actions answered. */
export function PageHeader({ account, message }: { account?: ReactNode; message?: ReactNode }) {
  return (
    <header>
      <div className={`h-16 border-b border-divider ${MARGINS}`}>
        <div className={`flex h-full items-center justify-between gap-4 ${CONTENT}`}>
          <p data-product="" className="flex items-center gap-2.5 font-heading text-lg leading-none font-semibold">
            <Mark />
            {PRODUCT_NAME}
          </p>
          {account}
        </div>
      </div>
      <div className={`${MARGINS} has-data-status-message:pt-5`}>
        <div className={CONTENT}>
          <div className="max-w-xl">{message}</div>
        </div>
      </div>
    </header>
  );
}

/** The statement, with `sentence` under its title, and the step. */
export function PageColumns({ sentence, children }: { sentence?: ReactNode; children: ReactNode }) {
  return (
    <div className={`flex flex-1 flex-col ${MARGINS}`}>
      <div data-columns="" className={`flex-1 lg:grid lg:grid-cols-[minmax(0,1fr)_24rem] lg:gap-16 ${CONTENT}`}>
        <aside className="hidden border-r border-divider py-16 pr-16 lg:flex lg:flex-col lg:justify-between lg:gap-16">
          <div className="flex flex-col gap-4">
            <p className="text-sm font-semibold text-brand">{PRODUCT_NAME}</p>
            <p data-statement-title="" className="font-heading text-[2.125rem] leading-[1.15] font-semibold tracking-[-0.025em] text-balance">
              {STATEMENT.title}
            </p>
            <div className="text-base text-muted-foreground">{sentence}</div>
          </div>
          <ul className="divide-y divide-divider border-y border-divider text-sm">
            {STATEMENT.points.map(({ title, text }) => (
              <li key={title} className="py-3 text-muted-foreground">
                <p className="font-semibold text-foreground">{title}</p>
                <p>{text}</p>
              </li>
            ))}
          </ul>
        </aside>
        <main className="mx-auto flex w-full max-w-sm flex-col gap-5 py-8 text-base lg:justify-center lg:py-16">{children}</main>
      </div>
    </div>
  );
}
