"use client";

import { usePathname } from "next/navigation";
import type { ReactNode } from "react";

import { useShownCompany } from "@/components/for-company";
import { KeptPlace } from "@/components/kept-place";
import { companyIn } from "@/lib/company-address";
import { apartOf } from "@/lib/company-label";

import { type Read, usePersonCompanies } from "./use-person-companies";

/** On a desktop the title follows on the same line, after a stroke. */
function BeforeTitle({ children }: { children: ReactNode }) {
  return (
    <div className="flex min-w-0 items-center gap-2">
      {children}
      <span aria-hidden="true" className="max-md:hidden">
        /
      </span>
    </div>
  );
}

/**
 * The company of the page, in the site header, for a person who has several: a phone hides the menu, and a folded one shows
 * initials alone (ADR-ARCH-098 section 2). When it could not be read, the header says so and names none.
 */
export function CompanyInHeader({ read }: { read: Read }) {
  const asked = companyIn(usePathname());
  const shown = useShownCompany();
  const { companies, unreadable, fresh } = usePersonCompanies(read);
  if (asked === undefined) return null;
  const company = companies?.find(({ id }) => id === asked);
  if (unreadable || (companies && !company && shown === asked)) return <BeforeTitle><p>Entreprise non lue</p></BeforeTitle>;
  // One company needs no telling; one that is not theirs is not spoken of.
  if (!company || companies!.length === 1) return null;
  const apart = apartOf(company.label);
  return (
    <KeptPlace beside className="min-w-0">
      {fresh && (
        <BeforeTitle>
          <p data-header-company="" className="flex min-w-0 flex-wrap gap-x-1.5">
            <span data-cut-name="" className="max-w-full truncate">
              {company.name}
            </span>
            {apart && <span className="max-w-[50ch] wrap-anywhere">{apart}</span>}
          </p>
        </BeforeTitle>
      )}
    </KeptPlace>
  );
}
