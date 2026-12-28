import {
  Bell,
  BookOpen,
  Building2,
  ChartColumn,
  CircleCheckBig,
  ClipboardCheck,
  FileChartColumn,
  FileText,
  HardHat,
  House,
  Mail,
  KeyRound,
  Languages,
  ListTodo,
  type LucideIcon,
  MessagesSquare,
  Settings,
  ShieldCheck,
  TriangleAlert,
  UserRound,
  Users,
  UsersRound,
} from "lucide-react";

/**
 * `ready`: the page does what it says. `coming`: it says « En préparation » and what it will be for.
 * `hidden`: it is in no menu, and its address is not found.
 */
export type EntryState = "ready" | "coming" | "hidden";

export type MenuEntry = {
  label: string;
  path: string;
  Icon: LucideIcon;
  state: EntryState;
  /** What the page is for, in one sentence. */
  sentence?: string;
  /** What the person will do there, while it is coming. */
  lines?: string[];
  /** The same, in titled groups. */
  groups?: { title: string; lines: string[] }[];
};

/** Entries that unfold under a word, without leaving the page. */
export type MenuFold = { label: string; Icon: LucideIcon; entries: MenuEntry[] };

export type MenuGroup = { title?: string; items: (MenuEntry | MenuFold)[] };

export type Menu = {
  /** The first thing to do: a link to an entry's page, which is not an entry. */
  create: { label: string; path: string };
  /** Beside it, a button with an envelope. */
  inbox: MenuEntry;
  groups: MenuGroup[];
  /** At the bottom of the menu. */
  secondary: MenuEntry[];
  account: MenuEntry[];
};

/** The menu as drawn: its envelope may be hidden, as any entry. */
export type ShownMenu = Omit<Menu, "inbox"> & { inbox?: MenuEntry };

// The one list of the product's menu: the menu and the pages are made from it. To make a
// capability ready, or to hide one, change its `state` here and nothing else.
export const MENU: Menu = {
  create: { label: "Nouveau chantier", path: "/chantiers" },
  inbox: {
    label: "Boîte de réception",
    path: "/boite-de-reception",
    Icon: Mail,
    state: "coming",
    sentence: "Ce qui vous est adressé : une action attribuée, une correction à vérifier, un retard.",
    lines: ["Voir ce qui attend une réponse de votre part.", "Ouvrir directement l'action ou le constat concerné.", "Garder ce que vous avez déjà traité."],
  },
  groups: [
    {
      items: [
        { label: "Accueil", path: "/", Icon: House, state: "ready" },
        {
          label: "Mes tâches",
          path: "/mes-taches",
          Icon: ListTodo,
          state: "coming",
          sentence: "Les actions dont vous êtes responsable, les plus urgentes en premier.",
          lines: ["Voir ce que vous devez faire, et pour quand.", "Dire qu'une action est faite, photo à l'appui.", "Signaler ce qui vous bloque."],
        },
      ],
    },
    {
      title: "Opérations",
      items: [
        {
          label: "Chantiers",
          path: "/chantiers",
          Icon: HardHat,
          state: "coming",
          sentence: "Tous les chantiers de l'entreprise, leur lieu et ce qu'il y reste à traiter.",
          lines: ["Ouvrir un chantier avec son adresse et ses dates.", "Voir les constats et les actions de chaque chantier.", "Retrouver les personnes qui y interviennent."],
        },
        {
          label: "Sécurité",
          Icon: ShieldCheck,
          entries: [
            {
              label: "Constats",
              path: "/constats",
              Icon: TriangleAlert,
              state: "coming",
              sentence: "Les dangers, les incidents et les accidents relevés sur les chantiers.",
              lines: ["Relever un constat sur place, avec une photo.", "Dire où il se trouve et sa gravité.", "Suivre ce qui est décidé pour le corriger."],
            },
            {
              label: "Actions correctives",
              path: "/actions-correctives",
              Icon: CircleCheckBig,
              state: "coming",
              sentence: "Qui corrige quoi, pour quand, et ce qui a été vérifié.",
              lines: ["Confier une correction à une personne, avec une date.", "Voir les actions en retard.", "Vérifier une correction avant de la clore."],
            },
            {
              label: "Audits et inspections",
              path: "/audits-et-inspections",
              Icon: ClipboardCheck,
              state: "coming",
              sentence: "Les contrôles menés sur les chantiers, point par point, et leur rapport.",
              lines: ["Préparer un contrôle à partir d'une liste de points.", "Répondre à chaque point sur le chantier.", "Partager le rapport du contrôle."],
            },
            {
              label: "Causeries sécurité",
              path: "/causeries-securite",
              Icon: MessagesSquare,
              state: "coming",
              sentence: "Les échanges de prévention avec les équipes : le sujet, la date, les présents.",
              lines: ["Choisir un sujet et prévoir une date.", "Noter les personnes présentes.", "Retrouver les causeries déjà faites."],
            },
          ],
        },
        {
          label: "Journal de chantier",
          path: "/journal-de-chantier",
          Icon: BookOpen,
          state: "coming",
          sentence: "La vie du chantier jour par jour : effectifs, livraisons, événements.",
          lines: ["Écrire ce qui s'est passé dans la journée.", "Ajouter des photos.", "Relire une journée passée."],
        },
        {
          label: "Documents",
          path: "/documents",
          Icon: FileText,
          state: "coming",
          sentence: "Les documents du chantier et de l'entreprise, au même endroit.",
          lines: ["Déposer un plan, une notice ou une consigne.", "Retrouver un document par chantier.", "Savoir quelle version est la dernière."],
        },
      ],
    },
    {
      title: "Pilotage",
      items: [
        {
          label: "Tableaux de bord",
          path: "/tableaux-de-bord",
          Icon: ChartColumn,
          state: "coming",
          sentence: "La situation de la sécurité, par chantier et pour toute l'entreprise.",
          lines: ["Comparer les chantiers entre eux.", "Voir ce qui progresse et ce qui prend du retard.", "Repérer les dangers qui reviennent."],
        },
        {
          label: "Rapports",
          path: "/rapports",
          Icon: FileChartColumn,
          state: "coming",
          sentence: "Les rapports à partager : audit, journée, période.",
          lines: ["Choisir un chantier et une période.", "Préparer un rapport à envoyer.", "Retrouver les rapports déjà faits."],
        },
      ],
    },
    {
      title: "Organisation",
      items: [
        {
          label: "Membres",
          path: "/membres",
          Icon: Users,
          state: "coming",
          sentence: "Les personnes de l'entreprise et ce à quoi elles ont accès.",
          lines: ["Inviter une personne.", "Choisir ce qu'elle peut voir et faire.", "Retirer l'accès de quelqu'un qui part."],
        },
        {
          label: "Équipes",
          path: "/equipes",
          Icon: UsersRound,
          state: "coming",
          sentence: "Les équipes et les chantiers où elles interviennent.",
          lines: ["Réunir des personnes dans une équipe.", "Affecter une équipe à un chantier.", "Voir qui intervient où."],
        },
      ],
    },
  ],
  secondary: [
    {
      label: "Paramètres",
      path: "/parametres",
      Icon: Settings,
      state: "coming",
      sentence: "Les réglages de l'entreprise, en quatre groupes.",
      groups: [
        { title: "Entreprise", lines: ["Informations générales", "Rôles et permissions", "Journal d'activité"] },
        { title: "Configuration métier", lines: ["Modèles et listes de contrôle", "Préférences"] },
        { title: "Abonnement", lines: ["Abonnement et facturation"] },
        { title: "Intégrations", lines: ["Applications connectées", "API et webhooks"] },
      ],
    },
  ],
  account: [
    {
      label: "Mon profil",
      path: "/mon-profil",
      Icon: UserRound,
      state: "coming",
      sentence: "Votre nom et votre fonction, tels que vos collègues les voient.",
      lines: ["Corriger votre nom.", "Indiquer votre fonction."],
    },
    {
      label: "Compte et sécurité",
      path: "/compte-et-securite",
      Icon: KeyRound,
      state: "coming",
      sentence: "Les adresses et numéros qui vous connectent, et vos appareils.",
      lines: ["Ajouter ou retirer une adresse e-mail ou un numéro.", "Voir les appareils où vous êtes connecté."],
    },
    {
      label: "Mes entreprises",
      path: "/mes-entreprises",
      Icon: Building2,
      state: "ready",
      sentence: "Les entreprises où vous pouvez entrer.",
    },
    {
      label: "Préférences de notification",
      path: "/preferences-de-notification",
      Icon: Bell,
      state: "coming",
      sentence: "Ce dont vous voulez être prévenu, et comment.",
      lines: ["Choisir ce qui mérite de vous prévenir.", "Choisir entre un message et un e-mail."],
    },
    {
      label: "Langue",
      path: "/langue",
      Icon: Languages,
      state: "coming",
      sentence: "La langue de Rocelis. Aujourd'hui, le français.",
      lines: ["Choisir la langue des écrans.", "Choisir la langue des messages que vous recevez."],
    },
  ],
};

export const isFold = (item: MenuEntry | MenuFold): item is MenuFold => "entries" in item;

/** Every entry of a list, hidden ones included, in the menu's order. */
export function entriesOf(menu: ShownMenu): MenuEntry[] {
  return [...(menu.inbox ? [menu.inbox] : []), ...menu.groups.flatMap(({ items }) => items.flatMap((item) => (isFold(item) ? item.entries : [item]))), ...menu.secondary, ...menu.account];
}

/** The entry of an address, or undefined when the list has none there or hides it. */
export function entryAt(path: string, menu: Menu = MENU): MenuEntry | undefined {
  return entriesOf(menu).find((entry) => entry.path === path && entry.state !== "hidden");
}

/** The menu as drawn: without what is hidden, nor what would be left empty. */
export function shownMenu(menu: Menu = MENU): ShownMenu {
  const shown = (entries: MenuEntry[]) => entries.filter(({ state }) => state !== "hidden");
  const groups = menu.groups
    .map(({ title, items }) => ({
      title,
      items: items
        .map((item) => (isFold(item) ? { ...item, entries: shown(item.entries) } : item))
        .filter((item) => (isFold(item) ? item.entries.length > 0 : item.state !== "hidden")),
    }))
    .filter(({ items }) => items.length > 0);
  return { create: menu.create, inbox: shown([menu.inbox])[0], groups, secondary: shown(menu.secondary), account: shown(menu.account) };
}
