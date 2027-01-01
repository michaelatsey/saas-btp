import Link from "next/link";
import { type ReactNode, Suspense } from "react";

import { ActionArrow } from "@/components/action-arrow";
import { OutsideMenu } from "@/components/outside-menu";
import { PageTitle } from "@/components/page-title";
import { StatusBadge } from "@/components/status-badge";
import { buttonVariants } from "@/components/ui/button";
import { FOUNDING_PATH } from "@/lib/founding-page";
import { cn } from "@/lib/utils";
import { readWorkspacesForPage } from "@/server/data/found-company";

import { FoundedMessage } from "./founded-message";
import { NotRead } from "./not-read";
import { WithoutCompany } from "./without-company";
import { WorkspacesProvider } from "./workspaces-context";

type Parts = { sessionEnded: ReactNode; children: ReactNode };

async function Company({ sessionEnded, children }: Parts) {
  const { workspaces, number } = await readWorkspacesForPage();
  if (workspaces === "ended") return <OutsideMenu>{sessionEnded}</OutsideMenu>;
  if (workspaces === "unreadable") return <NotRead />;
  const page = (
    <WorkspacesProvider workspaces={workspaces} number={number}>
      {children}
    </WorkspacesProvider>
  );
  if (workspaces.length > 0) return page;
  return (
    <WithoutCompany number={number} companyPage={page}>
      <PageTitle step="Entreprise">Vous n&apos;avez pas encore d&apos;entreprise sur Rocelis.</PageTitle>
      <Link href={FOUNDING_PATH} data-slot="button" className={cn(buttonVariants({ size: "lg" }), "w-full")}>
        Créer mon entreprise
        <ActionArrow />
      </Link>
      <p>Si votre entreprise utilise déjà Rocelis, adressez-vous à la personne qui en est responsable.</p>
    </WithoutCompany>
  );
}

/**
 * The page, `children`, for a person who has a company, who is given its names (`./workspaces-context.tsx`);
 * what else there is to say otherwise. `sessionEnded` is shown when their session turns out to be over.
 */
export function CompanyHome(parts: Parts) {
  return (
    <>
      {/* Above whatever the read gives: the founder knows it already. */}
      <FoundedMessage />
      <Suspense fallback={<StatusBadge status="waiting">Lecture en cours</StatusBadge>}>
        <Company {...parts} />
      </Suspense>
    </>
  );
}
