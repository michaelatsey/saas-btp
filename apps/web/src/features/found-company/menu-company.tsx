"use client";

import { COMPANIES, CompanySquare } from "@/components/company-place";
import { useIsFresh, useReadAgain } from "@/components/fresh-names";
import { KeptPlace } from "@/components/kept-place";
import { initialsOf } from "@/lib/initials";
import type { Workspace } from "@/server/data/found-company";

/**
 * The one company of the person: its initials and its name, and the workspace's when it differs, for as long as they may
 * be shown. One line each, as shadcn/ui draws them: « Mes entreprises » has the whole names.
 */
export function MenuCompany({ workspace: { name, company }, number }: { workspace: Workspace; number: number }) {
  const fresh = useIsFresh(number);
  const { unreachable } = useReadAgain();
  const initials = fresh ? initialsOf(company ?? name) : undefined;
  return (
    <>
      <CompanySquare label="Entreprise">{initials && <span data-company-initials="">{initials}</span>}</CompanySquare>
      <KeptPlace className="min-w-0 flex-1 text-left text-sm leading-tight" waiting={unreachable && <p>La connexion manque.</p>}>
        {fresh && (
          <div data-menu-company="">
            <p className="truncate font-medium">{company ?? name}</p>
            {company !== undefined && company !== name && <p className="truncate text-xs">{name}</p>}
          </div>
        )}
      </KeptPlace>
    </>
  );
}

/** Several companies, none chosen for the person, or nothing known of them yet. */
export function MenuCompanies() {
  return (
    <>
      <CompanySquare />
      <span className="truncate font-medium">{COMPANIES.label}</span>
    </>
  );
}
