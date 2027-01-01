/** The address of the page where a person founds their company (BP-001, ADR-ARCH-090, ADR-ARCH-098). */
export const FOUNDING_PATH = "/companies/new";

/** Whether the value of `FOUNDING_PAGE_OPEN` opens that page: only when it is exactly `true`. The proxy and the page both ask. */
export const opensFoundingPage = (value: string | undefined): boolean => value === "true";
