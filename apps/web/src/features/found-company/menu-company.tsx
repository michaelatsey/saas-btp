"use client";

import { COMPANIES, CompanySquare, PlaceText } from "@/components/company-place";
import { useReadAgain } from "@/components/fresh-names";
import { KeptPlace } from "@/components/kept-place";
import { useSidebar } from "@/components/ui/sidebar";
import { apartOf, type CompanyLabel, type NamedCompany } from "@/lib/company-label";
import { initialsOf } from "@/lib/initials";

type Parts = { company: NamedCompany & { label: CompanyLabel; workspaces: string[] }; fresh: boolean };

/** What a screen reader hears of the button when the menu, folded to its icons, hides its words. */
function FoldedName({ children }: { children: string }) {
  const { state, isMobile } = useSidebar();
  return state === "collapsed" && !isMobile && <span className="sr-only">{children}</span>;
}

/**
 * The company that the person is in: its initials and its name, for as long as they may be shown, and under it what tells
 * it from another of theirs, or else the name of its one workspace when it differs.
 */
export function MenuCompany({ company: { label, name, workspaces }, fresh }: Parts) {
  const { unreachable } = useReadAgain();
  const initials = fresh ? initialsOf(name) : undefined;
  const [workspace, ...others] = workspaces;
  const under = apartOf(label) ?? (others.length === 0 && workspace !== name ? workspace : undefined);
  return (
    <>
      <CompanySquare label="Entreprise">{initials && <span data-company-initials="">{initials}</span>}</CompanySquare>
      <KeptPlace className="min-w-0 flex-1 text-left group-data-[collapsible=icon]:hidden" waiting={unreachable && <p>La connexion manque.</p>}>
        {fresh && <PlaceText name={name} under={under} />}
      </KeptPlace>
      {fresh && <FoldedName>{[name, under].filter(Boolean).join(" ")}</FoldedName>}
    </>
  );
}

/** Several companies and none of them entered, or nothing known of them yet. */
export function MenuCompanies() {
  return (
    <>
      <CompanySquare />
      <span className="truncate font-medium group-data-[collapsible=icon]:hidden">{COMPANIES.label}</span>
      <FoldedName>{COMPANIES.label}</FoldedName>
    </>
  );
}
