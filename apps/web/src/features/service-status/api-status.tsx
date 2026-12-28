import { connection } from "next/server";

import { RefreshButton } from "@/components/refresh-button";
import { StatusMessage } from "@/components/status-message";
import { readApiStatus } from "@/server/data/service-status";

export async function ApiStatus() {
  // Read at request time: the status is never prerendered.
  await connection();
  const status = await readApiStatus();
  if (status === "available") {
    return (
      <p className="sr-only" data-api-status={status}>
        Le service répond.
      </p>
    );
  }
  return (
    <div className="flex flex-col gap-5" data-api-status={status}>
      <StatusMessage word="Indisponible">Le service ne répond pas. Vérifiez votre connexion, puis vérifiez à nouveau.</StatusMessage>
      <RefreshButton variant="outline">Vérifier à nouveau</RefreshButton>
    </div>
  );
}

export function ApiStatusPending() {
  return (
    <p className="sr-only" data-api-status="pending">
      Vérification en cours
    </p>
  );
}
