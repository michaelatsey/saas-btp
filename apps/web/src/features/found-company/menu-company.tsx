"use client";

import type { ReactNode } from "react";

import { useIsFresh, useReadAgain } from "@/components/fresh-names";
import { KeptPlace } from "@/components/kept-place";
import { MENU } from "@/components/menu-entries";
import { initialsOf } from "@/lib/initials";
import type { Workspace } from "@/server/data/found-company";

/** « Mes entreprises », to which the company's place leads: it says so without a name to show. */
export const [COMPANIES] = MENU.company;

/** The square of the team switcher. `label` stands for what it holds, which is not read out. */
function Square({ label, children }: { label?: string; children?: ReactNode }) {
  return (
    <div
      {...(label ? { role: "img", "aria-label": label } : { "aria-hidden": true })}
      className="flex aspect-square size-8 items-center justify-center rounded-lg bg-sidebar-primary text-sidebar-primary-foreground"
    >
      {children ?? <COMPANIES.Icon aria-hidden="true" />}
    </div>
  );
}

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
      <Square label="Entreprise">{initials && <span data-company-initials="">{initials}</span>}</Square>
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
      <Square />
      <span className="truncate font-medium">{COMPANIES.label}</span>
    </>
  );
}
