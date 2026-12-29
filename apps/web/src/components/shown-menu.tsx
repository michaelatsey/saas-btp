"use client";

import { createContext, type ReactNode, useContext } from "react";

import { entryAt, type Menu, type MenuEntry, type MenuGroup, shownMenu } from "./menu-entries";

/** What the layout draws around a page: the menu's groups, the account's pages, and what the site header says. */
export type ShownMenu = {
  groups: MenuGroup[];
  account: MenuEntry[];
  title: string;
  /** Where the person is, drawn by the header in place of the title; it then holds the page's title itself. */
  trail?: ReactNode;
  create?: Menu["create"];
};

/** Another menu than the product's, given above the layout by the pages that have their own (the example company). */
export const ShownMenuContext = createContext<ShownMenu | undefined>(undefined);

/** The menu to draw at an address: the one given above, or the product's. */
export function useShownMenu(path: string): ShownMenu {
  const given = useContext(ShownMenuContext);
  if (given) return given;
  const { groups, account, create } = shownMenu();
  return { groups, account, title: entryAt(path)?.label ?? "", create: path === "/" ? create : undefined };
}
