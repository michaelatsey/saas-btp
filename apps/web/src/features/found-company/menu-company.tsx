"use client";

import { useIsFresh, useReadAgain } from "@/components/fresh-names";
import { KeptPlace } from "@/components/kept-place";
import type { Workspace } from "@/server/data/found-company";

/** Three lines at most, so that the entries and the account stay in view: « Mes entreprises » has the whole name. */
export function MenuCompany({ workspace: { name, company }, number }: { workspace: Workspace; number: number }) {
  const fresh = useIsFresh(number);
  const { unreachable } = useReadAgain();
  return (
    <KeptPlace className="text-sm" waiting={unreachable && <p>La connexion manque.</p>}>
      {fresh && (
        <div data-menu-company="">
          <p className="line-clamp-3 font-medium wrap-anywhere">{company ?? name}</p>
          {company !== undefined && company !== name && <p className="line-clamp-3 text-muted-foreground wrap-anywhere">{name}</p>}
        </div>
      )}
    </KeptPlace>
  );
}
