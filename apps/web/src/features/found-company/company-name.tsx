import { Suspense } from "react";

import { readWorkspacesForPage } from "@/server/data/found-company";

import { CompanyMenu } from "./company-menu";
import { MenuCompanies, MenuCompany } from "./menu-company";

async function Name() {
  const { workspaces, number } = await readWorkspacesForPage();
  // Several: changing from one to another comes later, and none is chosen for the person.
  return Array.isArray(workspaces) && workspaces.length === 1 ? <MenuCompany workspace={workspaces[0]} number={number} /> : <MenuCompanies />;
}

/** The company's place, under the product's name; no name is there until it is read. */
export function CompanyName() {
  return (
    <CompanyMenu>
      <Suspense fallback={<MenuCompanies />}>
        <Name />
      </Suspense>
    </CompanyMenu>
  );
}
