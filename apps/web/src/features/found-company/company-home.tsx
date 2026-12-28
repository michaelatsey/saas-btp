import { type ReactNode, Suspense } from "react";

import { PageTitle } from "@/components/page-title";
import { RefreshButton } from "@/components/refresh-button";
import { StatusBadge } from "@/components/status-badge";
import { StatusMessage } from "@/components/status-message";
import { readWorkspaces, type Workspace } from "@/server/data/found-company";

const NEXT = "Vos chantiers et vos contrôles sécurité s'afficheront ici. Vous n'avez rien à faire pour le moment.";

async function Company({ sessionEnded }: { sessionEnded: ReactNode }) {
  const workspaces = await readWorkspaces();
  if (workspaces === "ended") return sessionEnded;
  if (workspaces === "unreadable") {
    // Never that they have none (BP001-AC-26).
    return (
      <>
        <PageTitle step="Entreprise">Vos informations n&apos;ont pas pu être lues</PageTitle>
        <StatusMessage>Nous ne pouvons pas dire pour l&apos;instant si vous avez une entreprise sur Rocelis. Réessayez dans un instant.</StatusMessage>
        <RefreshButton>Réessayer</RefreshButton>
      </>
    );
  }
  if (workspaces.length === 0) {
    return (
      <>
        <PageTitle step="Entreprise">Vous n&apos;avez pas encore d&apos;entreprise sur Rocelis.</PageTitle>
        <p>Si votre entreprise utilise déjà Rocelis, adressez-vous à la personne qui en est responsable.</p>
      </>
    );
  }
  return workspaces.length === 1 ? <OneWorkspace {...workspaces[0]} /> : <SeveralWorkspaces workspaces={workspaces} />;
}

/** The word « espace » is not for a person who has one: they read the names alone. */
function OneWorkspace({ name, company }: Workspace) {
  return (
    <>
      <PageTitle step="Entreprise">{company ?? name}</PageTitle>
      {company !== undefined && company !== name && <p className="font-semibold wrap-anywhere">{name}</p>}
      <p>{NEXT}</p>
    </>
  );
}

function SeveralWorkspaces({ workspaces }: { workspaces: Workspace[] }) {
  return (
    <>
      <PageTitle step="Entreprise">Vos espaces de travail</PageTitle>
      <ul className="flex flex-col divide-y divide-divider border-y border-divider">
        {workspaces.map(({ name, company }, index) => (
          <li key={index} className="py-4 wrap-anywhere">
            <p className="font-semibold">{company ?? name}</p>
            {company !== undefined && <p>Espace de travail : {name}</p>}
          </li>
        ))}
      </ul>
      <p>{NEXT}</p>
    </>
  );
}

/** The signed-in person's company. `sessionEnded` is shown when their session turns out to be over. */
export function CompanyHome({ sessionEnded }: { sessionEnded: ReactNode }) {
  return (
    <Suspense fallback={<StatusBadge status="waiting">Lecture en cours</StatusBadge>}>
      <Company sessionEnded={sessionEnded} />
    </Suspense>
  );
}
