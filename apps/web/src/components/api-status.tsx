import { CircleCheck, LoaderCircle, TriangleAlert } from "lucide-react";
import { connection } from "next/server";

import { readApiStatus } from "@/server/api-status";
import { serverClients } from "@/server/clients";

// A status is shown by its colour, an icon and a French word, never by colour alone
// (design/field-interface-rules.md). The icon and the word are drawn in `<status>-foreground` on
// `<status>`, a pair the theme's contrast test measures at 4.5:1.
const STATUS = {
  available: {
    Icon: CircleCheck,
    word: "Disponible",
    sentence: "Le service répond.",
    className: "bg-success text-success-foreground",
  },
  unavailable: {
    Icon: TriangleAlert,
    word: "Indisponible",
    sentence: "Le service ne répond pas. Vérifiez votre connexion, puis vérifiez à nouveau.",
    className: "bg-warning text-warning-foreground",
  },
} as const;

export async function ApiStatus() {
  // Read at request time: the status is never prerendered.
  await connection();
  const clients = serverClients();
  const status = await readApiStatus(clients.api);
  const { Icon, word, sentence, className } = STATUS[status];
  return (
    <div className="flex flex-col gap-3" data-api-status={status}>
      <p className={`inline-flex items-center gap-2 self-start rounded-lg px-3 py-2 text-base font-semibold ${className}`}>
        <Icon aria-hidden="true" data-status-icon="" className="size-6" />
        {word}
      </p>
      <p className="text-base">{sentence}</p>
    </div>
  );
}

export function ApiStatusPending() {
  return (
    <div className="flex flex-col gap-3" data-api-status="pending">
      <p className="inline-flex items-center gap-2 self-start rounded-lg bg-muted px-3 py-2 text-base font-semibold text-foreground">
        <LoaderCircle aria-hidden="true" className="size-6 animate-spin" />
        Vérification en cours
      </p>
    </div>
  );
}
