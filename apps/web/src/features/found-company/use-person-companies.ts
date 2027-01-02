"use client";

import { useEffect, useMemo, useState } from "react";

import { useIsFresh } from "@/components/fresh-names";
import { companiesOf, labelsOf } from "@/lib/company-label";
import type { Workspace, Workspaces } from "@/server/data/found-company";

/** A read of the person's workspaces, as a server component starts it, with its number. */
export type Read = Promise<{ workspaces: Workspaces; number: number }>;

/** None yet: no read has this number. */
const NO_READ = -1;
const NONE: Workspace[] = [];

/**
 * The companies of the person for what stands around a page: the last read that ended, until the next one does, so that
 * nothing around it waits or is made again. `fresh`: whether its names may be shown.
 */
export function usePersonCompanies(read: Read) {
  const [last, setLast] = useState<Awaited<Read>>();
  useEffect(() => {
    let late = false;
    void read.then(
      (now) => void (late || setLast(now)),
      // Cut on its way: said as a read that failed is, until the next one.
      () => void (late || setLast((before) => ({ workspaces: "unreadable", number: before?.number ?? NO_READ }))),
    );
    return () => void (late = true);
  }, [read]);
  const fresh = useIsFresh(last?.number ?? NO_READ);
  const workspaces = Array.isArray(last?.workspaces) ? last.workspaces : undefined;
  const companies = useMemo(() => {
    const own = companiesOf(workspaces ?? NONE);
    const labels = labelsOf(own);
    return own.map((company, index) => ({ ...company, label: labels[index] }));
  }, [workspaces]);
  return { companies: workspaces && companies, workspaces, unreadable: last?.workspaces === "unreadable", fresh };
}
