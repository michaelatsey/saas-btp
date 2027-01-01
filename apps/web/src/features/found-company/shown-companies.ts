// From a page that shows the person's companies to the founding page: which ones they were shown when they chose to found
// another (BP001-R8). In the memory of the open document only, never an address, a storage nor a log, and for one opening.

/** Their identifiers. */
let carried: string[] | undefined;

/** What the person has on the screen as they choose; nothing, which also forgets an earlier choice, when the names are withheld. */
export const carryShown = (companyIds: string[] | undefined) => void (carried = companyIds);

/** Gives them once. */
export function takeShown(): string[] | undefined {
  const shown = carried;
  carried = undefined;
  return shown;
}
