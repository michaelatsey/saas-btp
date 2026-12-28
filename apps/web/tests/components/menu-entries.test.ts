import { existsSync, readdirSync } from "node:fs";
import { join, relative } from "node:path";
import { fileURLToPath } from "node:url";

import { createElement, isValidElement, type ReactElement, type ReactNode } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { afterEach, describe, expect, it, vi } from "vitest";

import { EntryPage, entryMetadata } from "../../src/components/entry-page";
import { entriesOf, entryAt, isFold, MENU, type EntryState, shownMenu } from "../../src/components/menu-entries";
import { AppSidebar } from "../../src/components/app-sidebar";
import { SidebarProvider } from "../../src/components/ui/sidebar";
import { TooltipProvider } from "../../src/components/ui/tooltip";

vi.mock("next/navigation", () => ({
  notFound: () => {
    throw new Error("not found");
  },
}));

const ROUTES = fileURLToPath(new URL("../../src/app/(product)", import.meta.url));
const entries = entriesOf(MENU);

/** The addresses that have a route file, whatever the list says of them. */
function routes(): string[] {
  return readdirSync(ROUTES, { recursive: true, withFileTypes: true })
    .filter(({ name }) => name === "page.tsx")
    .map(({ parentPath }) => `/${relative(ROUTES, parentPath)}`);
}

const html = (node: ReactNode) => renderToStaticMarkup(isValidElement(node) ? node : createElement("div", null, node));
const menu = () =>
  html(createElement(TooltipProvider, null, createElement(SidebarProvider, null, createElement(AppSidebar, { path: "/", company: null, account: null, unfolded: true, onUnfold: () => {} }))));
const page = (path: string) => html(createElement(EntryPage, { path }) as ReactElement);

describe("the one list of the menu", () => {
  it("has the groups and the entries the product offers, in their order", () => {
    const words = MENU.groups.map(({ title, items }) => [title, items.map((item) => (isFold(item) ? [item.label, item.entries.map(({ label }) => label)] : item.label))]);
    expect(words).toEqual([
      [undefined, ["Vue d'ensemble", "Boîte de réception", "Mes tâches"]],
      ["Opérations", ["Chantiers", ["Sécurité", ["Constats", "Actions correctives", "Audits et inspections", "Causeries sécurité"]], "Journal de chantier", "Documents"]],
      ["Pilotage", ["Tableaux de bord", "Rapports"]],
      ["Organisation", ["Membres", "Équipes"]],
    ]);
    expect([MENU.create, MENU.secondary.map(({ label }) => label)]).toEqual([{ label: "Nouveau chantier", path: "/chantiers" }, ["Paramètres"]]);
    expect(MENU.account.map(({ label }) => label)).toEqual(["Mon profil", "Compte et sécurité", "Mes entreprises", "Préférences de notification", "Langue"]);
  });

  it("gives each entry one address, which has its route file, and each route file its entry", () => {
    const paths = entries.map(({ path }) => path);
    expect(new Set(paths).size).toBe(paths.length);
    expect(routes().sort()).toEqual([...paths].sort());
  });

  it("says of each entry that is coming what it is for, and what the person will do there", () => {
    for (const { label, state, sentence, lines, groups } of entries.filter((entry) => entry.state !== "ready")) {
      expect(sentence, label).toMatch(/\.$/);
      expect((groups ?? lines ?? []).length, `${label} (${state})`).toBeGreaterThanOrEqual(2);
      expect((groups ?? lines ?? []).length, label).toBeLessThanOrEqual(4);
    }
  });
});

describe("what an entry's state alone changes", () => {
  const entry = entryAt("/constats")!;
  const before = entry.state;
  const become = (state: EntryState) => void (entry.state = state);
  afterEach(() => become(before));

  it("coming: it is in the menu, and its page says so", () => {
    expect(menu()).toContain('href="/constats"');
    expect(page("/constats")).toContain("En préparation");
  });

  it("ready: it stays in the menu, and its page no longer says that it is coming", () => {
    become("ready");
    expect(menu()).toContain('href="/constats"');
    expect(page("/constats")).toContain("Les dangers");
    expect(page("/constats")).not.toContain("En préparation");
  });

  it("hidden: it is in no menu and its page is not found, its route file still there", () => {
    become("hidden");
    expect(menu()).not.toContain("Constats");
    expect(menu()).toContain("Actions correctives");
    expect(() => page("/constats")).toThrow("not found");
    expect(() => entryMetadata("/constats")).toThrow("not found");
    expect(existsSync(join(ROUTES, "constats/page.tsx"))).toBe(true);
    expect(routes().sort()).toEqual(entriesOf(MENU).map(({ path }) => path).sort());
  });

  it("hidden, all of a fold: the word that unfolds goes too", () => {
    const fold = MENU.groups.flatMap(({ items }) => items.filter(isFold))[0];
    const states = fold.entries.map(({ state }) => state);
    fold.entries.forEach((one) => (one.state = "hidden"));
    expect(shownMenu().groups.flatMap(({ items }) => items.map(({ label }) => label))).not.toContain("Sécurité");
    fold.entries.forEach((one, index) => (one.state = states[index]));
  });
});
