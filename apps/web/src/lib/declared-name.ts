// The measure of a company's name and of a workspace's (BP001-R7, BP-001 contract.md §2), as the API's
// `DeclaredName` makes it: the API gives one message for a name that is missing and for one that is too long
// (ADR-ARCH-040), so the page tells them apart by this.

/** The most characters a name may hold, one for each Unicode scalar value. */
export const MAX_NAME_LENGTH = 200;

// Unicode's White_Space, which .NET's `string.Trim()` removes. JavaScript's `trim()` is another set: it leaves U+0085
// and removes U+FEFF. The look-behind makes a run of white space be tried once, from its beginning.
const AROUND = /^\p{White_Space}+|(?<!\p{White_Space})\p{White_Space}+$/gu;

export type Measure = {
  /** The name as the API keeps it: nothing else of it is changed. */
  trimmed: string;
  /** How many characters it holds, never UTF-16 code units (`length`). */
  length: number;
  defect: "missing" | "too-long" | undefined;
};

export function measureName(declared: string): Measure {
  const trimmed = declared.replace(AROUND, "");
  const { length } = Array.from(trimmed);
  return { trimmed, length, defect: length === 0 ? "missing" : length > MAX_NAME_LENGTH ? "too-long" : undefined };
}

/** Whether two names differ by the white space around them at most. */
export function sameName(one: string, other: string): boolean {
  return measureName(one).trimmed === measureName(other).trimmed;
}
