import { Settings, Users } from "lucide-react";

import { isFold, MENU, type MenuEntry, type MenuGroup } from "@/components/menu-entries";

import { COMPANIES, type Company, type Site } from "./companies";
import { type Act, may, sitesSeen } from "./permissions";

// Where the person is in the example: its addresses, the menu that follows them and where a choice leads. The page, its
// title, the menu and the header all ask this file, so that they never disagree.

const ROOT = "/exemple";
const SITES = "/chantiers";

/** A company, on all its sites or on one. */
export type Scope = { company: Company; site?: Site };

export type Place = Scope & {
  /** The page's own part of the address, the same in every company and site; empty for « Vue d'ensemble ». */
  page?: string;
  entry?: MenuEntry;
  /** Why no page is shown: a site or a page that is not for the person, or an address that leads nowhere. Nothing of it is given. */
  refused?: "site" | "page" | "unknown";
};

/** An entry of the example, before it has a place: `path` is the page's part of the address, and `needs` the act without which it is not there. */
type Page = MenuEntry & { needs?: Act };
type Pages = { title?: string; items: (Page | { label: string; Icon: MenuEntry["Icon"]; entries: Page[] })[] };

/** What an entry of the product's menu needs here. */
const NEEDS: Record<string, Act> = {
  "/tableaux-de-bord": "see-steering",
  "/rapports": "see-steering",
  "/informations": "manage-company",
  "/membres": "invite",
  "/roles": "manage-company",
  "/reglages": "manage-company",
};

/** The entries that speak of the whole company: not on one site. */
const OF_COMPANY = [SITES, "/informations", "/membres", "/roles", "/reglages"];

const OVERVIEW = {
  sentence: "Ce qu'il faut savoir en arrivant : ce qui est urgent, ce qui est en retard.",
  lines: ["Voir les dangers les plus graves.", "Voir les corrections en retard.", "Ouvrir directement ce qui vous attend."],
};

const THIS_SITE: Pages = {
  title: "Ce chantier",
  items: [
    {
      label: "Équipe du chantier",
      path: "/equipe-du-chantier",
      Icon: Users,
      state: "coming",
      sentence: "Les personnes qui interviennent sur ce chantier, et leur fonction.",
      lines: ["Voir qui est sur le chantier.", "Savoir à qui s'adresser."],
    },
    {
      label: "Réglages du chantier",
      path: "/reglages-du-chantier",
      Icon: Settings,
      state: "coming",
      sentence: "Ce qui vaut pour ce chantier seulement.",
      lines: ["Corriger son nom, son adresse et ses dates.", "Choisir qui y intervient."],
      needs: "set-site",
    },
  ],
};

/** An entry of the product's list, with its words. No page of the example is ready because the product's is. */
function pageOf(entry: MenuEntry): Page {
  const page = entry.path === "/" ? { ...entry, ...OVERVIEW, path: "" } : entry;
  return { ...page, state: "coming", needs: NEEDS[entry.path] };
}

/** Every group of the menu of a scope, whatever the person may do. */
function groupsOf({ site }: Scope): Pages[] {
  const kept = (entry: MenuEntry) => !site || !OF_COMPANY.includes(entry.path);
  const groups = MENU.groups.map(({ title, items }) => ({
    title,
    items: items
      .map((item) => (isFold(item) ? { ...item, entries: item.entries.filter(kept).map(pageOf) } : item))
      .filter((item) => isFold(item) || kept(item))
      .map((item) => (isFold(item) ? item : pageOf(item))),
  }));
  return site ? [...groups, THIS_SITE] : groups;
}

const ACCOUNT = MENU.account.map(pageOf);

export function address({ company, site }: Scope, page = ""): string {
  return `${ROOT}/${company.slug}${site ? `${SITES}/${site.slug}` : ""}${page}`;
}

/** The menu of a scope: exactly the entries that the person may use there, each with its whole address. */
export function menuOf(scope: Scope): { groups: MenuGroup[]; account: MenuEntry[] } {
  const usable = ({ needs }: Page) => !needs || may(scope.company, needs, scope.site);
  const placed = ({ label, path, Icon, state, sentence, lines }: Page): MenuEntry => ({ label, path: address(scope, path), Icon, state, sentence, lines });
  const groups = groupsOf(scope)
    .map(({ title, items }) => ({
      title,
      items: items
        .map((item) => (isFold(item) ? { ...item, entries: item.entries.filter(usable).map(placed) } : item))
        .filter((item) => (isFold(item) ? item.entries.length > 0 : usable(item)))
        .map((item) => (isFold(item) ? item : placed(item))),
    }))
    .filter(({ items }) => items.length > 0);
  return { groups, account: ACCOUNT.map(placed) };
}

/** What an address of the example is. An address that names no company of the example is shown in the menu of the first one. */
export function placeAt(path: string): Place {
  const [, slug, ...rest] = path.split("/").filter((part) => part !== "");
  const company = COMPANIES.find((one) => one.slug === slug);
  if (!company) return { company: COMPANIES[0], refused: "unknown" };

  const onSite = `/${rest[0]}` === SITES && rest.length > 1;
  const site = onSite ? sitesSeen(company).find((one) => one.slug === rest[1]) : undefined;
  // One that is not theirs, and one that does not exist: the same answer.
  if (onSite && !site) return { company, refused: "site" };

  const scope: Scope = { company, site };
  const page = (onSite ? rest.slice(2) : rest).map((part) => `/${part}`).join("");
  const whole = address(scope, page);
  const { groups, account } = menuOf(scope);
  const entry = [...groups.flatMap(({ items }) => items.flatMap((item) => (isFold(item) ? item.entries : [item]))), ...account].find((one) => one.path === whole);
  if (entry) return { ...scope, page, entry };
  const exists = groupsOf(scope).some(({ items }) => items.some((item) => (isFold(item) ? item.entries : [item]).some((one) => one.path === page)));
  return { ...scope, refused: exists ? "page" : "unknown" };
}

/** The title of a place: never the name of what is refused. */
export function titleOf({ entry, refused }: Place): string {
  return entry?.label ?? (refused === "unknown" ? "Page introuvable" : "Page non accessible");
}

/** Where choosing a company or a site leads: the page the person is on when it is there for them, « Vue d'ensemble » otherwise. */
export function leadsTo({ page }: Place, scope: Scope): string {
  const same = address(scope, page);
  return placeAt(same).refused ? address(scope) : same;
}
