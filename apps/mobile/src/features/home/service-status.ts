import { CircleCheck, LoaderCircle, TriangleAlert } from "lucide-react-native";

import type { Status } from "@/ui/status";

// The service's states, shown by the first screen only (src/ui/status.ts says what a status is).
export type ServiceState = "available" | "unavailable" | "checking";

export const SERVICE: Record<ServiceState, Status> = {
  available: { tone: "success", Icon: CircleCheck, word: "Disponible", sentence: "Le service répond." },
  unavailable: {
    tone: "warning",
    Icon: TriangleAlert,
    word: "Indisponible",
    sentence: "Le service ne répond pas. Vérifiez votre connexion, puis vérifiez à nouveau.",
  },
  checking: { tone: "warning", Icon: LoaderCircle, word: "Vérification en cours" },
};
