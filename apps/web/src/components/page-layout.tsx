import type { ReactNode } from "react";

import { PRODUCT_NAME, STATEMENT } from "@/lib/product";

import { Mark } from "./mark";

// The layout every page shares with the identity host's (ADR-ARCH-092, design/README.md): the header, then
// two columns from 64rem, the statement and the step, and the step alone below. A change here is a change
// of `PageView` and `PageStylesheet` too: e2e/hosts-alike.spec.ts measures both.

/** What is centred on the page: a box of 1024px at most, its side margins included, so 944px of content from 64rem. */
const CONTENT = "mx-auto w-full max-w-5xl px-5 lg:px-10";

/** The product's content, with the margins of shadcn/ui's `dashboard-01`. */
const PRODUCT_CONTENT = "w-full px-4 lg:px-6";

/** The whole page: its content, then its foot. */
export function PageFrame({ children, foot }: { children: ReactNode; foot?: ReactNode }) {
  return (
    <div className="flex flex-1 flex-col">
      {children}
      {foot && (
        <footer className="has-data-status-message:border-t has-data-status-message:border-divider has-data-status-message:py-5">
          <div className={CONTENT}>{foot}</div>
        </footer>
      )}
    </div>
  );
}

/**
 * The mark and the product's name, the account beside them, and under the line what the account's actions
 * answered. In the product's layout, `bar` takes the place of the first line, and `service` follows the message.
 */
export function PageHeader({ account, message, bar, service }: { account?: ReactNode; message?: ReactNode; bar?: ReactNode; service?: ReactNode }) {
  const inProduct = bar !== undefined;
  return (
    <header role="banner">
      {bar ?? (
        <div className="h-16 border-b border-divider">
          <div className={`flex h-full items-center justify-between gap-4 ${CONTENT}`}>
            <p data-product="" className="flex items-center gap-2.5 font-heading text-lg leading-none font-semibold">
              <Mark />
              {PRODUCT_NAME}
            </p>
            {account}
          </div>
        </div>
      )}
      <div className={inProduct ? "has-data-status-message:pt-4 md:has-data-status-message:pt-6" : "has-data-status-message:pt-5"}>
        <div className={inProduct ? PRODUCT_CONTENT : CONTENT}>
          {/* One element whatever the layout: what it announces must outlive a change from one to the other. */}
          <div className="peer max-w-xl">{message}</div>
          <div className="peer-has-data-status-message:has-data-status-message:mt-5">{service}</div>
        </div>
      </div>
    </header>
  );
}

/**
 * The statement, with `sentence` under its title, and the step. `inProduct` gives the content the whole
 * width, without the statement; `nested`, the columns are in a `main` already (`SidebarInset`), which is the page's
 * landmark in the product only: the element is the same in both, so what it holds keeps its state.
 */
export function PageColumns({ sentence, inProduct = false, nested = false, children }: { sentence?: ReactNode; inProduct?: boolean; nested?: boolean; children: ReactNode }) {
  const Content = nested ? "div" : "main";
  return (
    <div className="flex flex-1 flex-col">
      <div data-columns="" className={inProduct ? `flex-1 ${PRODUCT_CONTENT}` : `flex-1 lg:grid lg:grid-cols-[minmax(0,1fr)_24rem] lg:gap-16 ${CONTENT}`}>
        {!inProduct && <Statement sentence={sentence} />}
        <Content
          role={nested && !inProduct ? "main" : undefined}
          className={
            inProduct
              ? "flex w-full flex-col gap-4 py-4 text-base md:gap-6 md:py-6"
              : "mx-auto flex w-full max-w-sm flex-col gap-5 py-8 text-base lg:justify-center lg:py-16"
          }
        >
          {children}
        </Content>
      </div>
    </div>
  );
}

function Statement({ sentence }: { sentence?: ReactNode }) {
  return (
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
  );
}
