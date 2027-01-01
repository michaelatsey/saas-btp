// Weighs the pages that a change can make heavier (apps/web/CLAUDE.md, "Build and test", says how to call it).
// Standard input: the paths changed, one per line. Standard output: one line `measure: {...}` per value, or `measure: no-page`.
// Exit code: 0 under the ceilings, 1 above one, 2 when the measure could not be made, whose cause is on standard error.
import { spawnSync } from "node:child_process";
import { mkdtempSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { delimiter, join } from "node:path";
import { text } from "node:stream/consumers";
import { fileURLToPath } from "node:url";

import { answer, measuresOf, reachesPage } from "./page-weight.mjs";

const WEB = fileURLToPath(new URL("..", import.meta.url));

/**
 * Runs a tool of apps/web, all it writes going to standard error, and returns its exit code.
 * @param {string} tool
 * @param {string[]} args
 * @param {Record<string, string>} env
 */
function run(tool, args, env) {
  // The screen tests' configuration starts `next` by its name too.
  const PATH = [join(WEB, "node_modules/.bin"), process.env.PATH].join(delimiter);
  const { status, error } = spawnSync(tool, args, { cwd: WEB, stdio: ["ignore", 2, 2], env: { ...process.env, ...env, PATH } });
  if (error) throw error;
  return status;
}

/** Builds the application and measures it. Every page each time: they share their layout, and the chunks the bundler makes of it all. */
function measure() {
  const output = mkdtempSync(join(tmpdir(), "saas-btp-web-measure-"));
  try {
    const report = join(output, "report.json");
    if (run("next", ["build"], { NODE_ENV: "production" }) !== 0) throw new Error("The build failed.");
    const status = run("playwright", ["test", "page-weight.spec.ts", "--grep", "@measure", "--project", "light", "--reporter", "list,json", "--output", join(output, "results")], {
      PLAYWRIGHT_JSON_OUTPUT_FILE: report,
      // A ceiling passed is this command's to tell: a test that fails here is a measure that could not be made.
      PAGE_WEIGHT_MEASURE_ONLY: "true",
    });
    return { status, measures: measuresOf(JSON.parse(readFileSync(report, "utf8"))) };
  } finally {
    rmSync(output, { recursive: true, force: true });
  }
}

try {
  const paths = (await text(process.stdin)).split("\n").filter((line) => line.trim() !== "");
  // Not `no-page`: what lists the change may have failed.
  if (paths.length === 0) throw new Error("No path on standard input.");
  if (!paths.some(reachesPage)) {
    console.log("measure: no-page");
  } else {
    /** @type {Record<string, Record<string, number>>} */
    const ceilings = JSON.parse(readFileSync(join(WEB, "e2e/page-weight-ceilings.json"), "utf8"));
    const expected = Object.entries(ceilings).flatMap(([page, kinds]) => Object.keys(kinds).map((kind) => `${page}, ${kind}`));
    const { status, measures } = measure();
    const { lines, code } = answer(status, measures, expected);
    for (const line of lines) console.log(line);
    if (code === 2) console.error("The measure failed, or its values are not all there, once each.");
    process.exitCode = code;
  }
} catch (error) {
  console.error(error);
  process.exitCode = 2;
}
