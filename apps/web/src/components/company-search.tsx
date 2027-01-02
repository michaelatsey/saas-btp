"use client";

import { Search } from "lucide-react";
import type { ReactNode, Ref } from "react";

// `Menu.FilterProvider` and `Menu.Input`, each from its own file: Turbopack puts every part that the application takes from
// `@base-ui/react/menu` in what all pages load, and the filter alone passes the ceiling of the first page (e2e/page-weight-ceilings.json).
import { MenuFilterProvider } from "../../node_modules/@base-ui/react/menu/filter-provider/MenuFilterProvider.mjs";
import { MenuInput } from "../../node_modules/@base-ui/react/menu/input/MenuInput.mjs";

// Loaded for the person who has enough companies to search among them: nobody else downloads it (ADR-ARCH-098 section 2).

type Parts = { query: string; saidBy: string; onQuery: (query: string) => void; field: Ref<HTMLInputElement>; highlight: boolean; children: (input: ReactNode) => ReactNode };

/** The search around a panel, whose field it gives: the focus stays there, while the arrows go from one entry to the next. */
export function CompanySearch({ query, saidBy, onQuery, field, highlight, children }: Parts) {
  return (
    // The panel filters by itself, so that its two last entries stay. Enter reaches nothing when no company is found.
    <MenuFilterProvider filter={null} value={query} onValueChange={onQuery} autoHighlight={highlight}>
      {children(
        <div className="mb-1.5 flex min-h-10 shrink-0 items-center gap-2 rounded-md border border-input px-2 has-focus-visible:ring-2 has-focus-visible:ring-ring max-md:min-h-12">
          <Search aria-hidden="true" className="size-4 shrink-0 text-muted-foreground" />
          <MenuInput
            // Base UI leaves it without the focus after a tap. Here the search is what the panel opens on.
            ref={field}
            aria-label="Rechercher une entreprise"
            // The number of companies, heard with the field: a status there from the start is not announced.
            aria-describedby={saidBy}
            placeholder="Rechercher une entreprise"
            className="min-w-0 flex-1 self-stretch bg-transparent text-base outline-none placeholder:text-muted-foreground"
          />
        </div>,
      )}
    </MenuFilterProvider>
  );
}
