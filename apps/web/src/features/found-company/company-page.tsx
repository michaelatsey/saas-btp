import { type ReactNode, Suspense } from "react";

import { EntryPage } from "@/components/entry-page";
import { ShownCompany } from "@/components/for-company";
import { StatusBadge } from "@/components/status-badge";
import { addressOf, COMPANY } from "@/lib/company-address";
import { readCompanyAccess } from "@/server/data/found-company";

import { EndedCompany } from "./ended-company";
import { HiddenCompany } from "./hidden-company";
import { NotRead } from "./not-read";


type Parts = {
  /** The page's route in the menu's list. */
  path: string;
  params: Promise<{ companyId: string }>;
  /** What the page does once it is ready, for a company that is the person's and their workspaces in it. */
  children?: (companyId: string, workspaces: string[]) => ReactNode;
};

/** What is the same for everybody: it takes the place of the page until its company is known to be the person's. */
function Waiting({ path }: { path: string }) {
  return (
    <EntryPage path={path}>
      {/* Said by a screen reader too: the focus stays on what opened the page. */}
      <div role="status">
        <StatusBadge status="waiting">Lecture en cours</StatusBadge>
      </div>
    </EntryPage>
  );
}

async function Company({ path, params, children }: Parts) {
  const { companyId } = await params;
  const access = await readCompanyAccess(companyId, { settings: path.startsWith(`${COMPANY}/settings/`) });
  if (access === "ended") {
    return (
      <EndedCompany waiting={<Waiting path={path} />}>
        <NotRead />
      </EndedCompany>
    );
  }
  if (access === "unreadable") return <NotRead />;
  if ("hidden" in access) return <HiddenCompany alone={access.alone} />;
  return (
    <>
      <ShownCompany path={addressOf(path, companyId)} companyId={companyId} />
      <EntryPage path={path}>{children?.(companyId, access.workspaces)}</EntryPage>
    </>
  );
}

/**
 * The page of a menu's entry for one company, which its address names (ADR-ARCH-098). The page's own read decides, at each
 * call, whether the company is the person's: neither the layout nor the proxy does.
 */
export function CompanyPage(parts: Parts) {
  return (
    <Suspense fallback={<Waiting path={parts.path} />}>
      <Company {...parts} />
    </Suspense>
  );
}
