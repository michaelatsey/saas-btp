import {
  CircleCheck,
  CloudOff,
  LoaderCircle,
  type LucideIcon,
  TriangleAlert,
  Wifi,
  WifiOff,
} from "lucide-react-native";

// Every status the first screen shows, each by its colour, an icon and a French word, never by colour
// alone (design/field-interface-rules.md, rule 5). The tone names one of rule 5's pairs, drawn
// `<tone>-foreground` on `<tone>`. A state not known yet is drawn in the warning pair, told apart by
// its own icon and word: rule 5 has no other pair.

export type Tone = "success" | "warning";

export type Status = {
  tone: Tone;
  Icon: LucideIcon;
  word: string;
  /** What the person can do now, when the word is not enough. */
  sentence?: string;
};

export type ServiceState = "available" | "unavailable" | "checking";
export type ConnectionState = "online" | "offline" | "unknown";
export type SyncState = "inactive";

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

export const CONNECTION: Record<ConnectionState, Status> = {
  online: { tone: "success", Icon: Wifi, word: "Connecté au réseau" },
  offline: { tone: "warning", Icon: WifiOff, word: "Hors connexion", sentence: "Vous pouvez continuer à travailler." },
  unknown: { tone: "warning", Icon: LoaderCircle, word: "Vérification de la connexion" },
};

export const SYNC: Record<SyncState, Status> = {
  inactive: { tone: "warning", Icon: CloudOff, word: "Synchronisation pas encore active" },
};

/** NetInfo's isConnected: null until the platform has answered. */
export function connectionState(isConnected: boolean | null | undefined): ConnectionState {
  if (isConnected === true) return "online";
  if (isConnected === false) return "offline";
  return "unknown";
}
