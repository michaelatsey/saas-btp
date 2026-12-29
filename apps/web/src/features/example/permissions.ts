import { type Company, PERSON, type Role, type Site } from "./companies";
import type { Correction } from "./findings";

// What the person may do in the example. This list is the example's: the product's own model is a decision to
// come. A screen asks `may`, never what the person's function or role is.

export const ACTS = [
  "see-all-sites",
  "see-steering",
  "assign",
  "verify-and-close",
  "create-site",
  "set-site",
  "invite",
  "manage-company",
  "record-finding",
] as const;

export type Act = (typeof ACTS)[number];

/** What everyone always may, whatever their role. Beside it, `mayReportDone`. */
const ALWAYS: readonly Act[] = ["record-finding"];

/** What each role starts with, beside that. */
const STARTS_WITH: Record<Role, readonly Act[]> = { owner: ACTS, administrator: ACTS, collaborator: [] };

const holds = ({ role }: Company, act: Act) => ALWAYS.includes(act) || STARTS_WITH[role].includes(act);

/** The sites of the company that the person may see. */
export function sitesSeen(company: Company): Site[] {
  return holds(company, "see-all-sites") ? company.sites : company.sites.filter(({ theirs }) => theirs);
}

/** Whether the person may do this act in the company, or on one site of it: never on a site they do not see. */
export function may(company: Company, act: Act, site?: Site): boolean {
  return holds(company, act) && (site === undefined || sitesSeen(company).includes(site));
}

/** Whether the person may say that a correction is done: one given to them, whatever their role, on a site they see. */
export function mayReportDone(company: Company, site: Site, { to }: Correction): boolean {
  return to === PERSON && sitesSeen(company).includes(site);
}
