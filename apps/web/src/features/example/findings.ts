// The example's constats: all invented. Their types, severities and states are those of
// docs/product/specifications/safety/constat.md, and they keep the rules of docs/product/scope-phase-1.md 4.6.

export type FindingType = "incident" | "accident" | "dangerous-situation";
export type Severity = "minor" | "major" | "critical";
export type FindingState = "pending" | "in-progress" | "resolved";

/** What someone must do about a constat, and when it was verified and closed. */
export type Correction = { title: string; to: string; due: Date; closedAt?: Date };

export type Finding = {
  id: string;
  /** The slugs of its one company and of its one site. */
  company: string;
  site: string;
  type: FindingType;
  severity: Severity;
  state: FindingState;
  title: string;
  /** Where on the site. */
  place: string;
  by: string;
  observedAt: Date;
  photos: number;
  corrections: Correction[];
};

const DAY = 24 * 60 * 60 * 1000;

/** The constats as they stand on the day `today`: every date is so many days before or after it, so a delay stays one. */
export function findingsOn(today: Date): Finding[] {
  const inDays = (days: number) => new Date(today.getTime() + days * DAY);
  const ago = (days: number) => inDays(-days);
  const open = (title: string, to: string, due: number): Correction => ({ title, to, due: inDays(due) });
  const closed = (title: string, to: string, due: number, at: number): Correction => ({ title, to, due: inDays(due), closedAt: ago(at) });

  const kouassi = { company: "kouassi-btp" };
  const cocody = { ...kouassi, site: "residence-cocody" };
  const yopougon = { ...kouassi, site: "immeuble-yopougon" };
  const bingerville = { ...kouassi, site: "villas-bingerville" };
  const lagune = { company: "lagune-construction" };
  const bassam = { ...lagune, site: "entrepot-bassam" };
  const koumassi = { ...lagune, site: "centre-koumassi" };
  const abidjan = { company: "abidjan-travaux" };
  const marcory = { ...abidjan, site: "residence-marcory" };
  const treichville = { ...abidjan, site: "ecole-treichville" };
  const plateau = { ...abidjan, site: "tour-plateau" };

  return [
    {
      id: "K-1", ...cocody, type: "dangerous-situation", severity: "critical", state: "in-progress", title: "Garde-corps absent au troisième étage",
      place: "Bâtiment A, troisième étage", by: "Yao N'Guessan", observedAt: ago(6), photos: 2, corrections: [open("Poser le garde-corps", "Serge Konan", -2)],
    },
    {
      id: "K-2", ...cocody, type: "dangerous-situation", severity: "major", state: "pending", title: "Câble électrique dénudé près de la bétonnière",
      place: "Zone de préparation du béton", by: "Fatou Diabaté", observedAt: ago(1), photos: 1, corrections: [],
    },
    {
      id: "K-3", ...cocody, type: "accident", severity: "major", state: "resolved", title: "Chute d'une échelle",
      place: "Cage d'escalier B", by: "Mariam Traoré", observedAt: ago(24), photos: 1,
      corrections: [closed("Remplacer l'échelle", "Yao N'Guessan", -18, 19), closed("Rappeler les règles à l'équipe", "Mariam Traoré", -16, 17)],
    },
    {
      id: "K-4", ...yopougon, type: "incident", severity: "minor", state: "resolved", title: "Outils laissés dans un passage",
      place: "Hall d'entrée", by: "Fatou Diabaté", observedAt: ago(12), photos: 0, corrections: [closed("Ranger les outils", "Fatou Diabaté", -10, 11)],
    },
    {
      id: "K-5", ...yopougon, type: "accident", severity: "critical", state: "in-progress", title: "Main coupée par une disqueuse",
      place: "Atelier du sous-sol", by: "Serge Konan", observedAt: ago(4), photos: 2,
      corrections: [closed("Retirer la disqueuse", "Serge Konan", -3, 3), open("Former l'équipe à la disqueuse", "Mariam Traoré", 5)],
    },
    {
      id: "K-6", ...yopougon, type: "dangerous-situation", severity: "major", state: "in-progress", title: "Échafaudage sans plancher complet",
      place: "Façade sur rue", by: "Mariam Traoré", observedAt: ago(9), photos: 1, corrections: [open("Compléter le plancher", "Yao N'Guessan", -4)],
    },
    {
      id: "K-7", ...bingerville, type: "dangerous-situation", severity: "minor", state: "pending", title: "Panneau d'entrée tombé",
      place: "Entrée du chantier", by: "Yao N'Guessan", observedAt: ago(2), photos: 0, corrections: [],
    },
    {
      id: "L-1", ...bassam, type: "dangerous-situation", severity: "critical", state: "pending", title: "Fouille sans protection au bord",
      place: "Côté nord", by: "Kofi Mensah", observedAt: ago(0), photos: 3, corrections: [],
    },
    {
      id: "L-2", ...bassam, type: "incident", severity: "major", state: "in-progress", title: "Charge tombée d'une grue, sans blessé",
      place: "Aire de levage", by: "Aminata Coulibaly", observedAt: ago(5), photos: 1, corrections: [open("Changer les élingues", "Kofi Mensah", 2)],
    },
    {
      id: "L-3", ...koumassi, type: "accident", severity: "minor", state: "in-progress", title: "Cheville foulée sur un sol inégal",
      place: "Cour intérieure", by: "Kofi Mensah", observedAt: ago(8), photos: 0, corrections: [open("Aplanir la cour", "Aminata Coulibaly", -1)],
    },
    {
      id: "L-4", ...koumassi, type: "dangerous-situation", severity: "major", state: "resolved", title: "Extincteur absent de la base de vie",
      place: "Base de vie", by: "Awa Kouassi", observedAt: ago(20), photos: 1, corrections: [closed("Installer un extincteur", "Aminata Coulibaly", -15, 14)],
    },
    {
      id: "A-1", ...marcory, type: "dangerous-situation", severity: "critical", state: "in-progress", title: "Trémie ouverte sans protection",
      place: "Deuxième étage", by: "Nadia Bamba", observedAt: ago(3), photos: 1, corrections: [open("Fermer la trémie", "Awa Kouassi", -1)],
    },
    {
      id: "A-2", ...marcory, type: "incident", severity: "minor", state: "pending", title: "Casques manquants pour les visiteurs",
      place: "Bureau de chantier", by: "Awa Kouassi", observedAt: ago(1), photos: 0, corrections: [],
    },
    {
      id: "A-3", ...treichville, type: "accident", severity: "critical", state: "resolved", title: "Chute de plain-pied avec fracture",
      place: "Préau", by: "Ibrahim Ouattara", observedAt: ago(30), photos: 2, corrections: [closed("Éclairer le préau", "Ibrahim Ouattara", -24, 25)],
    },
    {
      id: "A-4", ...plateau, type: "dangerous-situation", severity: "major", state: "pending", title: "Filet de protection déchiré",
      place: "Huitième étage", by: "Nadia Bamba", observedAt: ago(2), photos: 1, corrections: [],
    },
  ];
}

/** Whether a correction of the constat should have been closed before `today`. */
export function isLate({ corrections }: Finding, today: Date): boolean {
  return corrections.some(({ due, closedAt }) => closedAt === undefined && due < today);
}
