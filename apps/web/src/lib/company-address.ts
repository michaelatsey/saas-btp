import { FOUNDING_PATH } from "./founding-page";

/** The addresses of one company (ADR-ARCH-098), as a route's folder names them: the identifier takes the place of the last segment. */
export const COMPANY = "/companies/[companyId]";

/** Whether a value is the identifier of a company in the one form that an address holds: a UUID in lower case. */
export const isCompanyId = (value: unknown): value is string => typeof value === "string" && /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/.test(value);

/** What stands for the company in an address, whatever its form: it says nothing of whose it is. */
export function companyIn(path: string): string | undefined {
  const [, first, second] = path.split("/");
  return first === "companies" && path !== FOUNDING_PATH && second ? second : undefined;
}

/** The route of an address: the same for every company. */
export function templateOf(path: string): string {
  const company = companyIn(path);
  return company === undefined ? path : COMPANY + path.slice("/companies/".length + company.length);
}

/** The address that a route has for a company. */
export const addressOf = (template: string, companyId: string): string => template.replace(COMPANY, `/companies/${companyId}`);
