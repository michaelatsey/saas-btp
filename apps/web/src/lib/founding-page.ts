/** The address of the page where a person founds their company (BP-001, ADR-ARCH-090, ADR-ARCH-098). */
export const FOUNDING_PATH = "/companies/new";

/**
 * Of the workspaces that a page lists, the companies whose own name was read, once each: the only ones that the person was
 * shown (BP001-R8). Another is listed by its workspace's name, which does not say that the company is there.
 */
export const shownCompanies = (workspaces: readonly { organizationId: string; company?: string }[]): string[] => [
  ...new Set(workspaces.filter(({ company }) => company !== undefined).map(({ organizationId }) => organizationId)),
];
