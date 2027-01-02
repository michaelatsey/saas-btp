"use client";

import { createContext, type ReactNode, useContext, useMemo } from "react";

import { useIsFresh } from "@/components/fresh-names";
import { companiesOf, type CompanyLabel, labelsOf } from "@/lib/company-label";
import { shownCompanies } from "@/lib/founding-page";
import type { Workspace } from "@/server/data/found-company";

type Read = { workspaces: Workspace[]; number: number };

const WorkspacesContext = createContext<Read | undefined>(undefined);

/** Gives the pages the workspaces the layout read. No page holds a name of its own: Next.js keeps former pages in the document. */
export function WorkspacesProvider({ workspaces, number, children }: Read & { children: ReactNode }) {
  const read = useMemo(() => ({ workspaces, number }), [workspaces, number]);
  return <WorkspacesContext value={read}>{children}</WorkspacesContext>;
}

type Shown = {
  several: boolean;
  /** While they may be shown there. */
  workspaces?: Workspace[];
  /** The companies of these workspaces, once each, as they are named. */
  companies?: CompanyLabel[];
  /** Those of them that the page names. */
  shown?: string[];
};

/** For the page `path`: whether there are several workspaces, then what it may show of them. */
export function useWorkspaces(path: string): Shown {
  const read = useContext(WorkspacesContext);
  if (!read) throw new Error("WorkspacesProvider is missing above");
  const fresh = useIsFresh(read.number, path);
  const given = useMemo(
    () => ({
      workspaces: read.workspaces,
      companies: labelsOf(companiesOf(read.workspaces)),
      shown: shownCompanies(read.workspaces),
    }),
    [read],
  );
  return { several: read.workspaces.length > 1, ...(fresh && given) };
}
