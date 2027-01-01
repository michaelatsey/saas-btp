"use client";

import { COMPANIES, CompanySquare } from "@/components/company-place";
import { useShownCompany } from "@/components/for-company";
import { useIsFresh, useReadAgain } from "@/components/fresh-names";
import { KeptPlace } from "@/components/kept-place";
import { initialsOf } from "@/lib/initials";
import type { Workspace } from "@/server/data/found-company";

/**
 * The one company of the person: its initials and its name, and the workspace's when it differs, for as long as they may
 * be shown. One line each, as shadcn/ui draws them: « Mes entreprises » has the whole names. Not on a page of another company
 * of theirs, which the entries under it lead to.
 */
export function MenuCompany({ workspace: { organizationId, name, company }, number }: { workspace: Workspace; number: number }) {
  const fresh = useIsFresh(number);
  const { unreachable } = useReadAgain();
  const shown = useShownCompany();
  if (shown !== undefined && shown !== organizationId) return <MenuCompanies />;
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
