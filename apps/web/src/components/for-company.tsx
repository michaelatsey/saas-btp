"use client";

import { createContext, type ReactNode, Suspense, use, useContext, useLayoutEffect, useMemo, useState } from "react";

import { companyForMenu } from "./menu-entries";

/** What gives the company that the links around a page lead to: an identifier, never a name. */
type Source = { company?: string } | { path: string; companies: Promise<string[] | undefined>; shown?: string };
type Shown = { path: string; companyId: string };

const SourceContext = createContext<Source | undefined>(undefined);
const TellContext = createContext<(shown: Shown | undefined) => void>(() => {});

/**
 * `companies`: those of the person's workspaces, once read, or undefined when they could not be (`companyForMenu`).
 *
 * The links change with the path at once. While the same page is read again, as on a return to the tab, they stay as they
 * were, unlike the names (`fresh-names.tsx`): an entry opens without waiting for that read, and keeps the focus
 * (`e2e/tab-return.spec.ts`). Were another person there by then, such a link holds an identifier and no name, and its page asks
 * the API again with the session of that moment: it answers that the page is hidden.
 */
export function CompanyLinks({ path, companies, children }: { path: string; companies: Promise<string[] | undefined>; children: ReactNode }) {
  const [told, tell] = useState<Shown>();
  // Said by the page of one address, and true of no other: the frame outlives the page.
  const shown = told?.path === path ? told.companyId : undefined;
  const source = useMemo(() => ({ path, companies, shown }), [path, companies, shown]);
  return (
    <TellContext value={tell}>
      <SourceContext value={source}>{children}</SourceContext>
    </TellContext>
  );
}

/** The same links where no person's companies are read: to `company`, or to none. */
export function FixedCompany({ company, children }: { company?: string; children?: ReactNode }) {
  const source = useMemo(() => ({ company }), [company]);
  return <SourceContext value={source}>{children}</SourceContext>;
}

/**
 * How the page at `path` tells the frame that its company is the person's, when none of their workspaces says it
 * (ADR-ARCH-098 section 6). Rendered only after the server's answer, never from the address alone.
 */
export function ShownCompany({ path, companyId }: Shown) {
  const tell = useContext(TellContext);
  useLayoutEffect(() => {
    tell({ path, companyId });
    return () => tell(undefined);
  }, [tell, path, companyId]);
  return null;
}

/** The company of the page, when it is one that none of the person's workspaces gives (`ShownCompany`). */
export function useShownCompany(): string | undefined {
  const source = useContext(SourceContext);
  return source && "companies" in source ? source.shown : undefined;
}

type Parts = { waiting?: ReactNode; children: (companyId: string) => ReactNode };

function Known({ children }: Pick<Parts, "children">) {
  const source = useContext(SourceContext);
  if (!source) throw new Error("CompanyLinks is missing above");
  const company = "companies" in source ? companyForMenu(source.path, use(source.companies), source.shown) : source.company;
  return company === undefined ? null : children(company);
}

/** What leads to a company's pages: `waiting` while the person's companies are first read, nothing when there is none to lead to. */
export function ForCompany({ waiting, children }: Parts) {
  return (
    <Suspense fallback={waiting}>
      <Known>{children}</Known>
    </Suspense>
  );
}
