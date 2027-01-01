import { PageTitle } from "@/components/page-title";
import { RefreshButton } from "@/components/refresh-button";
import { StatusMessage } from "@/components/status-message";

/** The person's companies could not be read: never that they have none (BP001-AC-26). */
export function NotRead() {
  return (
    <div className="flex max-w-sm flex-col gap-5">
      <PageTitle level="h2" step="Entreprise">Vos informations n&apos;ont pas pu être lues</PageTitle>
      <StatusMessage>Nous ne pouvons pas dire pour l&apos;instant si vous avez une entreprise sur Rocelis. Réessayez dans un instant.</StatusMessage>
      <RefreshButton>Réessayer</RefreshButton>
    </div>
  );
}
