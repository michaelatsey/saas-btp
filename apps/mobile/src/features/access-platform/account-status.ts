import { CircleUserRound, LoaderCircle, UserRoundX } from "lucide-react-native";

import type { SessionView } from "@/session/session";
import type { Status } from "@/ui/status";

/** The account's states on this device, shown by its card only (src/ui/status.ts says what a status is). */
export const ACCOUNT: Record<SessionView["account"], Status> = {
  "signed-in": { tone: "success", Icon: CircleUserRound, word: "Connecté" },
  "signed-out": { tone: "warning", Icon: UserRoundX, word: "Non connecté" },
  loading: { tone: "warning", Icon: LoaderCircle, word: "Vérification du compte" },
};
