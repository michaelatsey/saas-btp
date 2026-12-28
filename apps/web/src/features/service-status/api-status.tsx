import { connection } from "next/server";

import { RefreshButton } from "@/components/refresh-button";
import { StatusBadge } from "@/components/status-badge";
import { StatusMessage } from "@/components/status-message";
import { readApiStatus } from "@/server/data/service-status";

export async function ApiStatus() {
  // Read at request time: the status is never prerendered.
  await connection();
  const status = await readApiStatus();
  if (status === "available") {
    return (
      <div className="flex flex-wrap items-center gap-3" data-api-status={status}>
        <StatusBadge status="success">Disponible</StatusBadge>
        <p className="text-base">Le service répond.</p>
      </div>
    );
  }
  return (
    <div className="flex flex-col gap-3" data-api-status={status}>
      <StatusMessage word="Indisponible">Le service ne répond pas. Vérifiez votre connexion, puis vérifiez à nouveau.</StatusMessage>
      <RefreshButton variant="outline">Vérifier à nouveau</RefreshButton>
    </div>
  );
}

export function ApiStatusPending() {
  return (
    <div className="flex" data-api-status="pending">
      <StatusBadge status="waiting">Vérification en cours</StatusBadge>
    </div>
  );
}
