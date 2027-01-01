import { COMPANY, templateOf } from "@/lib/company-address";

import { entryAt, type Menu, type MenuEntry, type MenuGroup, shownMenu } from "./menu-entries";

/** What the layout draws around a page: the menu's groups, the account's pages, and what the site header says. */
export type ShownMenu = {
  groups: MenuGroup[];
  account: MenuEntry[];
  title: string;
  create?: Menu["create"];
};

/** The product's menu, as drawn at an address. */
export function shownMenuAt(path: string): ShownMenu {
  const { groups, account, create } = shownMenu();
  const first = path === "/" || templateOf(path) === COMPANY;
  return { groups, account, title: entryAt(path)?.label ?? "", create: first ? create : undefined };
}
