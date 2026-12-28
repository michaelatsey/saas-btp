import { Suspense } from "react";

import { STATEMENT } from "@/lib/product";
import { readWorkspaces } from "@/server/data/found-company";

async function Sentence() {
  const workspaces = await readWorkspaces();
  // Only a person known to have no company is invited to create one: never one whose companies could not
  // be read (BP001-AC-26). When the session turns out to be over, the page is that of a signed-out person.
  const invited = workspaces === "ended" || workspaces.length === 0;
  return invited ? STATEMENT.invitation : STATEMENT.company;
}

/** What the statement says to a signed-in person; nothing until their companies are read. */
export function CompanySentence() {
  return (
    <Suspense>
      <Sentence />
    </Suspense>
  );
}
