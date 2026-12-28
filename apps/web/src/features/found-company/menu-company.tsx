"use client";

import { useIsFresh, useReadAgain } from "@/components/fresh-names";
import { KeptPlace } from "@/components/kept-place";
import type { Workspace } from "@/server/data/found-company";

/** One line each, as shadcn/ui draws them: « Mes entreprises » has the whole names. */
export function MenuCompany({ workspace: { name, company }, number }: { workspace: Workspace; number: number }) {
  const fresh = useIsFresh(number);
  const { unreachable } = useReadAgain();
  return (
    <KeptPlace className="min-w-0 flex-1 text-left text-sm leading-tight" waiting={unreachable && <p>La connexion manque.</p>}>
      {fresh && (
        <div data-menu-company="">
          <p className="truncate font-medium">{company ?? name}</p>
          {company !== undefined && company !== name && <p className="truncate text-xs">{name}</p>}
        </div>
      )}
    </KeptPlace>
  );
}
