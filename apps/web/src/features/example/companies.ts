// The example's companies, their sites and their members: all invented.

export type Role = "owner" | "administrator" | "collaborator";

/** `theirs`: the person is on it. A company may have others, which only who sees them all is shown. */
export type Site = { slug: string; name: string; theirs: boolean };

export type Member = { name: string; job: string };

export type Company = {
  slug: string;
  name: string;
  /** The person's own company, and not one that invited them. */
  own: boolean;
  /** The person's role there, and their function when it says more. */
  role: Role;
  job?: string;
  sites: Site[];
  members: Member[];
};

/** Who the person is in the example. */
export const PERSON = "Awa Kouassi";

const site = (slug: string, name: string, theirs = true): Site => ({ slug, name, theirs });

export const COMPANIES: Company[] = [
  {
    slug: "kouassi-btp",
    name: "Kouassi BTP",
    own: true,
    role: "owner",
    sites: [site("residence-cocody", "Résidence Cocody"), site("immeuble-yopougon", "Immeuble Yopougon"), site("villas-bingerville", "Villas Bingerville")],
    members: [
      { name: PERSON, job: "Direction" },
      { name: "Serge Konan", job: "Conduite de travaux" },
      { name: "Mariam Traoré", job: "Responsable sécurité" },
      { name: "Yao N'Guessan", job: "Chef de chantier" },
      { name: "Fatou Diabaté", job: "Cheffe d'équipe" },
    ],
  },
  {
    slug: "lagune-construction",
    name: "Lagune Construction",
    own: false,
    role: "administrator",
    job: "Responsable sécurité",
    sites: [site("entrepot-bassam", "Entrepôt Bassam"), site("centre-koumassi", "Centre Koumassi")],
    members: [
      { name: "Didier Aka", job: "Direction" },
      { name: PERSON, job: "Responsable sécurité" },
      { name: "Aminata Coulibaly", job: "Conduite de travaux" },
      { name: "Kofi Mensah", job: "Chef d'équipe" },
    ],
  },
  {
    slug: "abidjan-travaux",
    name: "Abidjan Travaux",
    own: false,
    role: "collaborator",
    job: "Chef de chantier",
    sites: [site("residence-marcory", "Résidence Marcory"), site("ecole-treichville", "École de Treichville"), site("tour-plateau", "Tour Plateau", false)],
    members: [
      { name: "Hervé Gnagne", job: "Direction" },
      { name: "Nadia Bamba", job: "Responsable sécurité" },
      { name: PERSON, job: "Chef de chantier" },
      { name: "Ibrahim Ouattara", job: "Chef d'équipe" },
    ],
  },
];

const ROLES: Record<Role, string> = { owner: "propriétaire", administrator: "administrateur", collaborator: "collaborateur" };

const capitalized = (words: string) => words.charAt(0).toLocaleUpperCase("fr") + words.slice(1);

/** The person's place in a company, in words: their function, then their role. */
export const placeIn = ({ job, role }: Company) => capitalized([job, ROLES[role]].filter((word) => word !== undefined).join(", "));

/** The same in one or two words, where the menu has no room for both: `placeIn` is in the menu that this one opens. */
export const shortPlaceIn = ({ job, role }: Company) => capitalized(job ?? ROLES[role]);
