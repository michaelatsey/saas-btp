/** The request header by which a read of the page says its number, which comes back beside the names it brought. */
export const PAGE_READ_HEADER = "x-page-read";

/** The number a request carries; 0, a document's own first read, without one or with anything but nine digits at most. */
export function pageReadNumber(header: string | null): number {
  return header !== null && /^\d{1,9}$/.test(header) ? Number(header) : 0;
}
