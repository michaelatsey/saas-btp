import { createElement, isValidElement, type ReactElement, type ReactNode } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { afterEach, describe, expect, it, vi } from "vitest";

import { EntryPage, entryMetadata } from "../../src/components/entry-page";
import { companyDestination, companyForMenu, entriesOf, entryAt, isFold, MENU, menuAt, needsCompany, type EntryState, shownMenu } from "../../src/components/menu-entries";
import { shownMenuAt } from "../../src/components/shown-menu";
import { AppSidebar } from "../../src/components/app-sidebar";
import { FixedCompany } from "../../src/components/for-company";
import { SidebarProvider } from "../../src/components/ui/sidebar";
import { TooltipProvider } from "../../src/components/ui/tooltip";
import { COMPANY } from "../../src/lib/company-address";
import { companyOf } from "../support/fake-identifiers.mjs";

vi.mock("next/navigation", () => ({
  notFound: () => {
    throw new Error("not found");
  },
}));

const entries = entriesOf(MENU);
const ID = companyOf("one");
const OTHER = companyOf("same-name");

/** The pages made by splitting another one, to which ADR-ARCH-098 section 5 gives a single line. */
const ONE_LINE = ["/account/security", "/account/devices", "/account/preferences", "/account/notifications", `${COMPANY}/settings/subscription`];

const html = (node: ReactNode) => renderToStaticMarkup(isValidElement(node) ? node : createElement("div", null, node));
const menu = (company?: string) => {
  const sidebar = createElement(AppSidebar, { path: "/", company: null, account: null, unfolded: true, onUnfold: () => {} });
  return html(createElement(TooltipProvider, null, createElement(SidebarProvider, null, createElement(FixedCompany, { company }, sidebar))));
};
const page = (path: string) => html(createElement(EntryPage, { path }) as ReactElement);

describe("the one list of the menu", () => {
  it("has the groups and the entries the product offers, in their order", () => {
    const words = MENU.groups.map(({ title, items }) => [title, items.map((item) => (isFold(item) ? [item.label, item.entries.map(({ label }) => label)] : item.label))]);
    expect(words).toEqual([
      [undefined, ["Vue d'ensemble", "Boîte de réception", "Mes tâches"]],
      ["Opérations", ["Chantiers", ["Sécurité", ["Constats", "Actions correctives", "Audits et inspections", "Causeries sécurité"]], "Journal de chantier", "Documents"]],
      ["Pilotage", ["Tableaux de bord", "Rapports"]],
    ]);
    expect(MENU.create).toEqual({ label: "Nouveau chantier", path: `${COMPANY}/sites` });
    expect(MENU.company.map(({ label }) => label)).toEqual(["Mes entreprises"]);
    expect(MENU.account.map(({ label }) => label)).toEqual(["Mon profil", "Compte et sécurité", "Appareils", "Préférences", "Notifications"]);
    expect(MENU.settings.map(({ label }) => label)).toEqual(["Informations", "Membres et équipes", "Rôles", "Abonnement"]);
  });

  it("gives each entry one address; their route files are in tests/architecture/routes.test.ts", () => {
    const paths = entries.map(({ path }) => path);
    expect(new Set(paths).size).toBe(paths.length);
  });

  it("says of each entry that is coming what it is for, and what the person will do there", () => {
    for (const { label, path, state, sentence, lines } of entries.filter((entry) => entry.state !== "ready")) {
      expect(sentence, label).toMatch(/\.$/);
      expect((lines ?? []).length, `${label} (${state})`).toBeGreaterThanOrEqual(ONE_LINE.includes(path) ? 1 : 2);
      expect((lines ?? []).length, label).toBeLessThanOrEqual(4);
    }
  });
});

describe("what an entry's state alone changes", () => {
  const CONSTATS = `${COMPANY}/safety/constats`;
  const entry = entryAt(CONSTATS)!;
  const before = entry.state;
  const become = (state: EntryState) => void (entry.state = state);
  afterEach(() => become(before));

  it("coming: it is in the menu, and its page says so", () => {
    expect(menu(ID)).toContain(`href="/companies/${ID}/safety/constats"`);
    expect(page(CONSTATS)).toContain("En préparation");
  });

  it("ready: it stays in the menu, and its page no longer says that it is coming", () => {
    become("ready");
    expect(menu(ID)).toContain(`href="/companies/${ID}/safety/constats"`);
    expect(page(CONSTATS)).toContain("Les dangers");
    expect(page(CONSTATS)).not.toContain("En préparation");
  });

  it("hidden: it is in no menu and its page is not found", () => {
    become("hidden");
    expect(menu(ID)).not.toContain("Constats");
    expect(menu(ID)).toContain("Actions correctives");
    expect(() => page(CONSTATS)).toThrow("not found");
    expect(() => entryMetadata(CONSTATS)).toThrow("not found");
  });

  it("hidden, all of a fold: the word that unfolds goes too", () => {
    const fold = MENU.groups.flatMap(({ items }) => items.filter(isFold))[0];
    const states = fold.entries.map(({ state }) => state);
    fold.entries.forEach((one) => (one.state = "hidden"));
    expect(shownMenu().groups.flatMap(({ items }) => items.map(({ label }) => label))).not.toContain("Sécurité");
    fold.entries.forEach((one, index) => (one.state = states[index]));
  });
});

it("keeps, where the pages were split, every line that the former ones had", () => {
  const said = ["information", "subscription"].map((page) => entryAt(`${COMPANY}/settings/${page}`)!.lines);
  expect(said).toEqual([
    ["Corriger le nom, l'adresse et le téléphone.", "Ajouter le logo.", "Tenir les listes de contrôle.", "Lire le journal d'activité."],
    ["Gérer l'abonnement et les factures."],
  ]);
  expect(["security", "devices", "preferences", "notifications"].map((page) => entryAt(`/account/${page}`)!.lines)).toEqual([
    ["Ajouter ou retirer une adresse e-mail ou un numéro."],
    ["Voir les appareils où vous êtes connecté."],
    ["Choisir la langue."],
    ["Choisir ce dont vous voulez être prévenu."],
  ]);
});

it("gives `/` a title of its own, which no menu lists, and the first thing to do to a company's first page alone", () => {
  expect(shownMenuAt("/")).toMatchObject({ title: "Accueil", create: undefined });
  expect(entries.map(({ path }) => path)).not.toContain("/");
  expect(entryMetadata("/")).toEqual({ title: "Rocelis" });
  expect(shownMenuAt(`/companies/${ID}`)).toMatchObject({ title: "Vue d'ensemble", create: MENU.create });
  expect(shownMenuAt(`/companies/${ID}/sites`).create).toBeUndefined();
});

describe("the company of the menu", () => {
  const C = `/companies/${ID}`;
  it.each<[string, string, string[] | undefined, string | undefined, string | undefined]>([
    ["under one of theirs", `${C}/sites`, [OTHER, ID], undefined, ID],
    ["outside a company, with one", "/inbox", [ID], undefined, ID],
    ["outside a company, with several", "/", [ID, OTHER], undefined, undefined],
    ["outside a company, with none", "/", [], undefined, undefined],
    ["nothing read", "/", undefined, undefined, undefined],
    ["nothing read, under a company", C, undefined, undefined, undefined],
    ["under another person's, with one: as on `/`", `${C}/sites`, [OTHER], undefined, OTHER],
    ["under another person's, with several: as on `/`", `${C}/sites`, [OTHER, companyOf("port")], undefined, undefined],
    ["under a malformed one", "/companies/x/sites", [ID], undefined, ID],
    ["under one of theirs in upper case", `/companies/${ID.toUpperCase()}`, [ID, OTHER], undefined, undefined],
    ["under the one that the page shows", `${C}/settings/roles`, [OTHER], ID, ID],
    ["the one a page shows, at another's address", "/companies/x/settings/roles", [OTHER], ID, OTHER],
  ])("%s", (_name, path, companies, shown, company) => {
    expect(companyForMenu(path, companies, shown)).toBe(company);
  });

  it("gives every entry that needs one its address, and leaves them out without one", () => {
    const needing = MENU.groups.flatMap(({ items }) => items.filter(needsCompany).map(({ label }) => label));
    expect(needing).toEqual(["Vue d'ensemble", "Chantiers", "Sécurité", "Journal de chantier", "Documents", "Tableaux de bord", "Rapports"]);
    expect(menu(ID).split(`href="/companies/${ID}`)).toHaveLength(1 + 10);
    const without = menu();
    expect(without).not.toContain("/companies");
    for (const label of ["Boîte de réception", "Mes tâches"]) expect(without).toContain(label);
    for (const word of [...needing, "Opérations", "Pilotage"]) expect(without).not.toContain(word);
  });

  it("offers none of the pages of « Réglages » until one is built", () => {
    for (const { label } of MENU.settings) expect(menu(ID)).not.toContain(label);
    expect(menu(ID)).not.toContain("/settings");
  });
});

it("gives each address its menu, and its way back", () => {
  const C = `/companies/${ID}`;
  expect(menuAt("/account/profile")).toEqual({ menu: "person", back: "/" });
  for (const path of [`${C}/settings`, `${C}/settings/roles`]) expect(menuAt(path), path).toEqual({ menu: "settings", back: C });
  for (const path of [`${C}/safety/constats`, `${C}/corrective-actions`, `${C}/corrective-actions/1`]) expect(menuAt(path), path).toEqual({ menu: "safety", back: C });
  for (const path of ["/companies/new", "/sign-in", "/sign-in/complete"]) expect(menuAt(path), path).toEqual({ menu: "none" });
  for (const path of ["/", "/inbox", "/tasks", C, `${C}/sites`, `${C}/sites/new`, `${C}/site-follow-up/journal`, `${C}/safety-of-words`, "/accounts"]) expect(menuAt(path), path).toEqual({ menu: "main" });
});

describe("where a change of company leads (ADR-ARCH-098 section 4)", () => {
  const C = `/companies/${ID}`;
  it.each([
    ["the overview", C, ""],
    ["a list", `${C}/sites`, "/sites"],
    ["a page of a module", `${C}/safety/audits`, "/safety/audits"],
    ["a page of a module whose address is not under it", `${C}/corrective-actions`, "/corrective-actions"],
    ["a page of « Réglages »", `${C}/settings/members`, "/settings/members"],
    ["an object", `${C}/sites/${companyOf("port")}`, "/sites"],
    ["a form", `${C}/sites/new`, "/sites"],
    ["an object of a module", `${C}/safety/constats/${companyOf("port")}/edit`, "/safety/constats"],
    ["words that begin as an entry's", `${C}/sites-of-others`, ""],
    ["an entrance without a page", `${C}/safety`, ""],
    ["an address of no page", `${C}/unknown/part`, ""],
    ["a list with its filters", `${C}/sites?state=open&page=3#row`, "/sites"],
    ["a malformed company", "/companies/x/sites", "/sites"],
    ["the founding page", "/companies/new", ""],
    ...["/", "/inbox", "/tasks", "/inbox?from=me", ...["profile", "security", "devices", "preferences", "notifications", "companies"].map((page) => `/account/${page}`)].map((path) => [path, path, ""]),
  ])("%s", (_name, path, end) => {
    expect(companyDestination(path, OTHER)).toBe(`/companies/${OTHER}${end}`);
  });

  it("never leads to a page that the menu hides", () => {
    const entry = entryAt(`${COMPANY}/documents`)!;
    const before = entry.state;
    entry.state = "hidden";
    expect(companyDestination(`${C}/documents`, OTHER)).toBe(`/companies/${OTHER}`);
    entry.state = before;
  });
});

it("puts 4px between the entries of every group", () => {
  const lists = menu(ID).split("<ul").slice(1).map((list) => list.slice(0, list.indexOf(">")));
  expect(lists.length).toBeGreaterThan(4);
  for (const list of lists) {
    expect(list).toContain("gap-1");
    expect(list).not.toContain("gap-0");
  }
});
