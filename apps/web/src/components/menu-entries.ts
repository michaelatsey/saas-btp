import {
  Bell,
  BookOpen,
  Building2,
  ChartColumn,
  CircleCheckBig,
  CreditCard,
  ClipboardCheck,
  FileChartColumn,
  FileText,
  HardHat,
  House,
  Info,
  Mail,
  KeyRound,
  ListTodo,
  type LucideIcon,
  MessagesSquare,
  MonitorSmartphone,
  ShieldCheck,
  SlidersHorizontal,
  TriangleAlert,
  UserCog,
  UserRound,
  Users,
} from "lucide-react";

import { addressOf, COMPANY, companyIn, templateOf } from "@/lib/company-address";
import { FOUNDING_PATH } from "@/lib/founding-page";

/**
 * `ready`: the page does what it says. `coming`: it says « En préparation » and what it will be for.
 * `hidden`: it is in no menu, and its address is not found.
 */
export type EntryState = "ready" | "coming" | "hidden";

export type MenuEntry = {
  label: string;
  /** Its address, or its route when it is a page of a company (`@/lib/company-address`). */
  path: string;
  Icon: LucideIcon;
  state: EntryState;
  /** What the page is for, in one sentence. */
  sentence?: string;
  /** What the person will do there, while it is coming. */
  lines?: string[];
};

/** Entries that unfold under a word, without leaving the page. */
export type MenuFold = { label: string; Icon: LucideIcon; entries: MenuEntry[] };

export type MenuGroup = { title?: string; items: (MenuEntry | MenuFold)[] };

export type Menu = {
  /** The first thing to do, in the site header of « Vue d'ensemble »: a link to an entry's page, which is not an entry. */
  create: { label: string; path: string };
  groups: MenuGroup[];
  /** « Réglages »: in no menu until one of its pages is built, and open at their addresses (ADR-ARCH-098 sections 5 and 6). */
  settings: MenuEntry[];
  /** In the menu that the company's place opens. */
  company: MenuEntry[];
  /** In the menu of « Votre compte », which speaks of the person only. */
  account: MenuEntry[];
};

// The one list of the product's menu: the menu and the pages are made from it. To make a
// capability ready, or to hide one, change its `state` here and nothing else.
export const MENU: Menu = {
  create: { label: "Nouveau chantier", path: `${COMPANY}/sites` },
  groups: [
    {
      items: [
        { label: "Vue d'ensemble", path: COMPANY, Icon: House, state: "ready" },
        {
          label: "Boîte de réception",
          path: "/inbox",
          Icon: Mail,
          state: "coming",
          sentence: "Ce qui vous est adressé : une action attribuée, une correction à vérifier, un retard.",
          lines: ["Voir ce qui attend une réponse de votre part.", "Ouvrir directement l'action ou le constat concerné.", "Garder ce que vous avez déjà traité."],
        },
        {
          label: "Mes tâches",
          path: "/tasks",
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
          path: `${COMPANY}/sites`,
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
              path: `${COMPANY}/safety/constats`,
              Icon: TriangleAlert,
              state: "coming",
              sentence: "Les dangers, les incidents et les accidents relevés sur les chantiers.",
              lines: ["Relever un constat sur place, avec une photo.", "Dire où il se trouve et sa gravité.", "Suivre ce qui est décidé pour le corriger."],
            },
            {
              label: "Actions correctives",
              path: `${COMPANY}/corrective-actions`,
              Icon: CircleCheckBig,
              state: "coming",
              sentence: "Qui corrige quoi, pour quand, et ce qui a été vérifié.",
              lines: ["Confier une correction à une personne, avec une date.", "Voir les actions en retard.", "Vérifier une correction avant de la clore."],
            },
            {
              label: "Audits et inspections",
              path: `${COMPANY}/safety/audits`,
              Icon: ClipboardCheck,
              state: "coming",
              sentence: "Les contrôles menés sur les chantiers, point par point, et leur rapport.",
              lines: ["Préparer un contrôle à partir d'une liste de points.", "Répondre à chaque point sur le chantier.", "Partager le rapport du contrôle."],
            },
            {
              label: "Causeries sécurité",
              path: `${COMPANY}/safety/briefings`,
              Icon: MessagesSquare,
              state: "coming",
              sentence: "Les échanges de prévention avec les équipes : le sujet, la date, les présents.",
              lines: ["Choisir un sujet et prévoir une date.", "Noter les personnes présentes.", "Retrouver les causeries déjà faites."],
            },
          ],
        },
        {
          label: "Journal de chantier",
          path: `${COMPANY}/site-follow-up/journal`,
          Icon: BookOpen,
          state: "coming",
          sentence: "La vie du chantier jour par jour : effectifs, livraisons, événements.",
          lines: ["Écrire ce qui s'est passé dans la journée.", "Ajouter des photos.", "Relire une journée passée."],
        },
        {
          label: "Documents",
          path: `${COMPANY}/documents`,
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
          path: `${COMPANY}/dashboards`,
          Icon: ChartColumn,
          state: "coming",
          sentence: "La situation de la sécurité, par chantier et pour toute l'entreprise.",
          lines: ["Comparer les chantiers entre eux.", "Voir ce qui progresse et ce qui prend du retard.", "Repérer les dangers qui reviennent."],
        },
        {
          label: "Rapports",
          path: `${COMPANY}/reports`,
          Icon: FileChartColumn,
          state: "coming",
          sentence: "Les rapports à partager : audit, journée, période.",
          lines: ["Choisir un chantier et une période.", "Préparer un rapport à envoyer.", "Retrouver les rapports déjà faits."],
        },
      ],
    },
  ],
  settings: [
    {
      label: "Informations",
      path: `${COMPANY}/settings/information`,
      Icon: Info,
      state: "coming",
      sentence: "La fiche de l'entreprise, reprise sur les rapports.",
      // The last two wait here for pages of their own (ADR-ARCH-098 section 5).
      lines: ["Corriger le nom, l'adresse et le téléphone.", "Ajouter le logo.", "Tenir les listes de contrôle.", "Lire le journal d'activité."],
    },
    {
      label: "Membres et équipes",
      path: `${COMPANY}/settings/members`,
      Icon: Users,
      state: "coming",
      sentence: "Les personnes de l'entreprise et ce à quoi elles ont accès.",
      lines: ["Inviter une personne.", "Réunir des personnes dans une équipe.", "Retirer l'accès de quelqu'un qui part."],
    },
    {
      label: "Rôles",
      path: `${COMPANY}/settings/roles`,
      Icon: UserCog,
      state: "coming",
      sentence: "Ce que chacun peut faire dans l'entreprise.",
      lines: ["Choisir ce qu'un rôle permet.", "Donner un rôle, pour l'entreprise ou pour un chantier."],
    },
    {
      label: "Abonnement",
      path: `${COMPANY}/settings/subscription`,
      Icon: CreditCard,
      state: "coming",
      sentence: "Ce qui vaut pour toute l'entreprise.",
      lines: ["Gérer l'abonnement et les factures."],
    },
  ],
  company: [
    {
      label: "Mes entreprises",
      path: "/account/companies",
      Icon: Building2,
      state: "ready",
      sentence: "Les entreprises où vous pouvez entrer.",
    },
  ],
  account: [
    {
      label: "Mon profil",
      path: "/account/profile",
      Icon: UserRound,
      state: "coming",
      sentence: "Votre nom et votre fonction, tels que vos collègues les voient.",
      lines: ["Corriger votre nom.", "Indiquer votre fonction."],
    },
    {
      label: "Compte et sécurité",
      path: "/account/security",
      Icon: KeyRound,
      state: "coming",
      sentence: "Les adresses et numéros qui vous connectent.",
      lines: ["Ajouter ou retirer une adresse e-mail ou un numéro."],
    },
    {
      label: "Appareils",
      path: "/account/devices",
      Icon: MonitorSmartphone,
      state: "coming",
      sentence: "Vos appareils.",
      lines: ["Voir les appareils où vous êtes connecté."],
    },
    {
      label: "Préférences",
      path: "/account/preferences",
      Icon: SlidersHorizontal,
      state: "coming",
      sentence: "Vos réglages, dans toutes vos entreprises.",
      lines: ["Choisir la langue."],
    },
    {
      label: "Notifications",
      path: "/account/notifications",
      Icon: Bell,
      state: "coming",
      sentence: "Vos réglages, dans toutes vos entreprises.",
      lines: ["Choisir ce dont vous voulez être prévenu."],
    },
  ],
};

export const isFold = (item: MenuEntry | MenuFold): item is MenuFold => "entries" in item;

const entriesOfItem = (item: MenuEntry | MenuFold) => (isFold(item) ? item.entries : [item]);

/** Every entry of a list, hidden ones included, in the menu's order. */
export function entriesOf(menu: Menu): MenuEntry[] {
  return [...menu.groups.flatMap(({ items }) => items.flatMap(entriesOfItem)), ...menu.settings, ...menu.company, ...menu.account];
}

/** Whether an item leads to pages of a company: without one, it leads nowhere. */
export const needsCompany = (item: MenuEntry | MenuFold): boolean => entriesOfItem(item).every(({ path }) => path.startsWith(COMPANY));

/** `/`, which leads to the person's companies: in no menu. */
const HOME: MenuEntry = { label: "Accueil", path: "/", Icon: House, state: "ready" };

/** The entry of an address, whatever its company, or undefined when the list has none there or hides it. */
export function entryAt(address: string, menu: Menu = MENU): MenuEntry | undefined {
  if (address === HOME.path) return HOME;
  const path = templateOf(address);
  return entriesOf(menu).find((entry) => entry.path === path && entry.state !== "hidden");
}

/** The menu as drawn: without what is hidden, nor what would be left empty. */
export function shownMenu(menu: Menu = MENU): Menu {
  const shown = (entries: MenuEntry[]) => entries.filter(({ state }) => state !== "hidden");
  const groups = menu.groups
    .map(({ title, items }) => ({
      title,
      items: items
        .map((item) => (isFold(item) ? { ...item, entries: shown(item.entries) } : item))
        .filter((item) => (isFold(item) ? item.entries.length > 0 : item.state !== "hidden")),
    }))
    .filter(({ items }) => items.length > 0);
  return { create: menu.create, groups, settings: shown(menu.settings), company: shown(menu.company), account: shown(menu.account) };
}

/**
 * The company that the menu's entries lead to. Under a company's address, that one, once it is known to be the person's:
 * among `companies`, those of the workspaces they enter, or `shown`, the one that the page says it shows. Otherwise
 * their only company, and none when they have several or when nothing was read.
 */
export function companyForMenu(path: string, companies: string[] | undefined, shown?: string): string | undefined {
  const asked = companyIn(path);
  if (asked !== undefined && (asked === shown || companies?.includes(asked))) return asked;
  return companies?.length === 1 ? companies[0] : undefined;
}

/**
 * Where a change to the company `companyId` leads from the address `from` (the table of ADR-ARCH-098 section 4): the same
 * entry, the list that holds an object or a form, or the company's own page from what is above the companies. Neither the
 * identifiers nor the query of that address go with it.
 */
export function companyDestination(from: string, companyId: string): string {
  const [path] = from.split(/[?#]/);
  const route = companyIn(path) === undefined ? COMPANY : templateOf(path);
  // The company's own page holds every address of it: it is the one left when no entry does.
  const holding = entriesOf(MENU).filter(({ path: entry, state }) => state !== "hidden" && entry !== COMPANY && (route === entry || route.startsWith(`${entry}/`)));
  const nearest = holding.sort((one, other) => other.path.length - one.path.length)[0];
  return addressOf(nearest?.path ?? COMPANY, companyId);
}

/** `person`: the account's pages. `none`: the page is drawn without a menu. `back`: where the menu's way back leads. */
export type MenuPlace = { menu: "main" | "none" } | { menu: "person" | "settings" | "safety"; back: string };

/** Which menu a page has, from its address alone (the table of ADR-ARCH-098 section 5). Issue 653 draws each. */
export function menuAt(path: string): MenuPlace {
  const within = (...roots: string[]) => roots.some((root) => path === root || path.startsWith(`${root}/`));
  if (path === FOUNDING_PATH || within("/sign-in")) return { menu: "none" };
  if (within("/account")) return { menu: "person", back: "/" };
  const companyId = companyIn(path);
  if (companyId === undefined) return { menu: "main" };
  const company = `/companies/${companyId}`;
  if (within(`${company}/settings`)) return { menu: "settings", back: company };
  if (within(`${company}/safety`, `${company}/corrective-actions`)) return { menu: "safety", back: company };
  return { menu: "main" };
}
