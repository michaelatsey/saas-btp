"use client";

import { Menu } from "@base-ui/react/menu";
import { usePathname } from "next/navigation";
import { useState } from "react";

import { useMenuChoice } from "@/components/app-sidebar";
import { CompanyPanel, PanelButton } from "@/components/company-panel";
import { CompanyPlace } from "@/components/company-place";
import { useShownCompany } from "@/components/for-company";
import { useReadAgain } from "@/components/fresh-names";
import { companyDestination, companyForMenu } from "@/components/menu-entries";
import { SidebarMenu, SidebarMenuItem } from "@/components/ui/sidebar";
import { shownCompanies } from "@/lib/founding-page";

import { useFoundAnother } from "./found-another";
import { MenuCompanies, MenuCompany } from "./menu-company";
import { type Read, usePersonCompanies } from "./use-person-companies";

/**
 * The company's place in the product's menu, and the panel that it opens. The names alone change with a read: the button,
 * the panel once open and the focus outlive it. The button's tooltip holds no name.
 */
export function CompanyMenu({ read }: { read: Read }) {
  const path = usePathname();
  const chosen = useMenuChoice();
  const [handle] = useState(() => Menu.createHandle());
  const { companies, workspaces, unreadable, fresh } = usePersonCompanies(read);
  const { unreachable } = useReadAgain();
  const foundAnother = useFoundAnother();
  const shown = useShownCompany();
  const here = companyForMenu(path, companies?.map(({ id }) => id), shown);
  const present = companies?.find(({ id }) => id === here);

  const missing = unreachable ? "La connexion manque." : unreadable ? "Vos entreprises n'ont pas pu être lues." : undefined;
  const waiting = companies || missing ? undefined : "Lecture en cours";
  return (
    <SidebarMenu>
      <SidebarMenuItem>
        <PanelButton handle={handle} render={<CompanyPlace>{present ? <MenuCompany company={present} fresh={fresh} /> : <MenuCompanies />}</CompanyPlace>} />
        <CompanyPanel
          handle={handle}
          companies={companies?.map(({ id, label }) => ({ id, href: companyDestination(path, id), label: fresh ? label : undefined }))}
          present={present?.id}
          path={path}
          fresh={fresh}
          note={missing ?? waiting}
          founding={(named) => foundAnother(workspaces && fresh ? shownCompanies(workspaces).filter((id) => named.includes(id)) : undefined)}
          onChosen={chosen}
        />
      </SidebarMenuItem>
    </SidebarMenu>
  );
}
