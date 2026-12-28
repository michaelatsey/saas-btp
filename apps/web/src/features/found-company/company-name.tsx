import { Suspense } from "react";

import { readWorkspacesForPage } from "@/server/data/found-company";

import { MenuCompany } from "./menu-company";

async function Name() {
  const { workspaces, number } = await readWorkspacesForPage();
  // Several: changing from one to another comes later, and none is chosen for the person.
  return Array.isArray(workspaces) && workspaces.length === 1 ? <MenuCompany workspace={workspaces[0]} number={number} /> : null;
}

/** The company at the top of the menu; nothing until it is read. */
export function CompanyName() {
  return (
    <Suspense>
      <Name />
    </Suspense>
  );
}
