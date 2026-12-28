import { type ReactNode, Suspense } from "react";

import { ReadFor } from "@/components/fresh-names";
import { OutsideMenu } from "@/components/outside-menu";
import { PageTitle } from "@/components/page-title";
import { RefreshButton } from "@/components/refresh-button";
import { StatusBadge } from "@/components/status-badge";
import { StatusMessage } from "@/components/status-message";
import { readWorkspacesForPage } from "@/server/data/found-company";

import { WorkspacesProvider } from "./workspaces-context";

type Parts = { sessionEnded: ReactNode; children: ReactNode };

async function Company(parts: Parts) {
  const { workspaces, number } = await readWorkspacesForPage();
  return (
    <>
      <ReadFor number={number} />
      <Content {...parts} workspaces={workspaces} number={number} />
    </>
  );
}

function Content({ workspaces, number, sessionEnded, children }: Parts & Awaited<ReturnType<typeof readWorkspacesForPage>>) {
  if (workspaces === "ended") return <OutsideMenu>{sessionEnded}</OutsideMenu>;
  if (workspaces === "unreadable") {
    // Never that they have none (BP001-AC-26).
    return (
      <div className="flex max-w-sm flex-col gap-5">
        <PageTitle step="Entreprise">Vos informations n&apos;ont pas pu être lues</PageTitle>
        <StatusMessage>Nous ne pouvons pas dire pour l&apos;instant si vous avez une entreprise sur Rocelis. Réessayez dans un instant.</StatusMessage>
        <RefreshButton>Réessayer</RefreshButton>
      </div>
    );
  }
  if (workspaces.length === 0) {
    return (
      <OutsideMenu>
        <PageTitle step="Entreprise">Vous n&apos;avez pas encore d&apos;entreprise sur Rocelis.</PageTitle>
        <p>Si votre entreprise utilise déjà Rocelis, adressez-vous à la personne qui en est responsable.</p>
      </OutsideMenu>
    );
  }
  return (
    <WorkspacesProvider workspaces={workspaces} number={number}>
      {children}
    </WorkspacesProvider>
  );
}

/**
 * The page, `children`, for a person who has a company, who is given its names (`./workspaces-context.tsx`);
 * what else there is to say otherwise. `sessionEnded` is shown when their session turns out to be over.
 */
export function CompanyHome(parts: Parts) {
  return (
    <Suspense fallback={<StatusBadge status="waiting">Lecture en cours</StatusBadge>}>
      <Company {...parts} />
    </Suspense>
  );
}
