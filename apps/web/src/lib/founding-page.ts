/** The address of the page where a person founds their company (BP-001, ADR-ARCH-090). */
export const FOUNDING_PATH = "/creer-mon-entreprise";

/** Whether the value of `FOUNDING_PAGE_OPEN` opens that page: only when it is exactly `true`. The proxy and the page both ask. */
export const opensFoundingPage = (value: string | undefined): boolean => value === "true";
