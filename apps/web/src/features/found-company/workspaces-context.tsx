"use client";

import { createContext, type ReactNode, useContext, useMemo } from "react";

import { useIsFresh } from "@/components/fresh-names";
import type { Workspace } from "@/server/data/found-company";

type Read = { workspaces: Workspace[]; number: number };

const WorkspacesContext = createContext<Read | undefined>(undefined);

/** Gives the pages the workspaces the layout read. No page holds a name of its own: Next.js keeps former pages in the document. */
export function WorkspacesProvider({ workspaces, number, children }: Read & { children: ReactNode }) {
  const read = useMemo(() => ({ workspaces, number }), [workspaces, number]);
  return <WorkspacesContext value={read}>{children}</WorkspacesContext>;
}

/** For the page `path`: whether there are several workspaces, and the workspaces themselves while they may be shown there. */
export function useWorkspaces(path: string): { several: boolean; workspaces?: Workspace[] } {
  const read = useContext(WorkspacesContext);
  if (!read) throw new Error("WorkspacesProvider is missing above");
  const fresh = useIsFresh(read.number, path);
  return { several: read.workspaces.length > 1, workspaces: fresh ? read.workspaces : undefined };
}
