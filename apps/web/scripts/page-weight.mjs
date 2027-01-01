// The rules of the weight budget (WEB-P9, .claude-context/context/architecture/conventions/web.md): which changes are
// measured, and what the command answers. The measure is e2e/page-weight.spec.ts, its ceilings e2e/page-weight-ceilings.json.

/**
 * One weight and its ceiling, as the command prints it.
 * @typedef {{ what: string, value: number, unit: string, ceiling: number }} Measure
 */

// All of apps/web, its tests included: Tailwind reads every file there, and adds a class it finds in one to the
// stylesheet that is measured. The rest is what the build takes from outside.
const BUILT_FROM = [/^apps\/web\//, /^packages\//, /^(package\.json|pnpm-lock\.yaml|pnpm-workspace\.yaml|\.pnpmfile\.mjs)$/];

/**
 * Whether a change of this path can change what a page weighs. The file may no longer exist. Git writes a path that is
 * not plain ASCII between quotes.
 * @param {string} path
 */
export const reachesPage = (path) => BUILT_FROM.some((pattern) => pattern.test(path.trim().replace(/^"(.*)"$/, "$1")));

/** @param {Measure} measure */
export const overCeiling = ({ value, ceiling }) => value > ceiling;

/** The type of the annotation by which a test gives a measure. */
export const ANNOTATION = "measure";

/**
 * The measures in a report of Playwright's JSON reporter.
 * @param {any} report
 * @returns {Measure[]}
 */
export function measuresOf(report) {
  /** @param {any} suite @returns {any[]} */
  const specs = (suite) => [...(suite.specs ?? []), ...(suite.suites ?? []).flatMap(specs)];
  return specs(report)
    .flatMap(({ tests }) => tests)
    .flatMap(({ annotations }) => annotations)
    .filter(({ type }) => type === ANNOTATION)
    .map(({ description }) => JSON.parse(description));
}

const size = (/** @type {unknown} */ number) => Number.isSafeInteger(number) && Number(number) >= 0;

/**
 * What the command prints and its exit code: every measure expected, once each, or nothing and 2. A run that failed
 * measured nothing that holds, even when it gave values above their ceilings.
 * @param {number | null} status how the run that measured ended, null when a signal stopped it
 * @param {Measure[]} measures
 * @param {string[]} expected the `what` of each measure
 * @returns {{ lines: string[], code: 0 | 1 | 2 }}
 */
export function answer(status, measures, expected) {
  const names = measures.map(({ what }) => what);
  const whole = names.length === expected.length && expected.every((what) => names.includes(what));
  if (status !== 0 || !whole || !measures.every(({ value, unit, ceiling }) => size(value) && size(ceiling) && unit === "bytes")) return { lines: [], code: 2 };
  return {
    lines: measures.map(({ what, value, unit, ceiling }) => `measure: ${JSON.stringify({ what, value, unit, ceiling })}`),
    code: measures.some(overCeiling) ? 1 : 0,
  };
}
