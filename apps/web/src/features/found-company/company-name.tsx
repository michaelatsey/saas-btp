import { readWorkspacesForPage } from "@/server/data/found-company";

import { CompanyInHeader } from "./company-in-header";
import { CompanyMenu } from "./company-menu";

// Neither is awaited: the frame is there first, and the names come with the read, which is one for the whole page.

/** The company's place, under the product's name. */
export function CompanyName() {
  return <CompanyMenu read={readWorkspacesForPage()} />;
}

/** The company of the page, in the site header. */
export function CompanyOfPage() {
  return <CompanyInHeader read={readWorkspacesForPage()} />;
}
