import { spawnSync } from "node:child_process";
import { chmodSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { delimiter, join } from "node:path";

import { resolveAppConfig } from "../config/resolve";

// `eas build` evaluates app.config.ts a first time before it loads the EAS environment's variables
// (eas-cli 28.2.0, build/evaluateConfigWithEnvVarsAsync.js), so the staging build runs inside
// `eas env:exec`, which evaluates it too, to learn the project ID, before it has them
// (commandUtils/context/ProjectIdContextField.js). Whatever `eas` is called with must therefore
// resolve from the environment it is called in. The script is run as it is, with a stand-in for
// `eas` that records each call's variables and, as commands/env/exec.js does, runs env:exec's
// command through a shell with the environment's non-empty variables over its own.
const ROOT = join(__dirname, "..");
const SCRIPT: string = JSON.parse(readFileSync(join(ROOT, "package.json"), "utf8")).scripts["build:staging"];
const EAS_JSON = JSON.parse(readFileSync(join(ROOT, "eas.json"), "utf8"));
const WORKFLOW = readFileSync(join(ROOT, "../../.github/workflows/deliver-mobile-staging.yml"), "utf8");

const PROJECT_ID = "00000000-0000-4000-8000-000000000000";
const PREVIEW = {
  API_BASE_URL: "https://api.staging.example.test",
  IDENTITY_BASE_URL: "https://identity.staging.example.test",
  WEB_BASE_URL: "https://app.staging.example.test",
};
const VARIABLES = ["APP_VARIANT", "API_BASE_URL", "IDENTITY_BASE_URL", "WEB_BASE_URL", "EAS_PROJECT_ID"];

const STAND_IN = `#!${process.execPath}
const { appendFileSync } = require("node:fs");
const { spawnSync } = require("node:child_process");
const args = process.argv.slice(2);
const env = Object.fromEntries(${JSON.stringify(VARIABLES)}.map((name) => [name, process.env[name]]));
appendFileSync(process.env.EAS_CALLS, JSON.stringify({ args, env }) + "\\n");
if (args[0] === "env:exec") {
  const command = args.filter((arg) => !arg.startsWith("--"))[2];
  const variables = Object.entries(JSON.parse(process.env.EAS_VARIABLES)).filter(([, value]) => value);
  const { status } = spawnSync(command, { shell: true, stdio: "inherit", env: { ...process.env, ...Object.fromEntries(variables) } });
  process.exit(status ?? 1);
}
`;

type Call = { args: string[]; env: Record<string, string | undefined> };

let directory: string;
beforeEach(() => {
  directory = mkdtempSync(join(tmpdir(), "staging-build-"));
  writeFileSync(join(directory, "eas"), STAND_IN);
  chmodSync(join(directory, "eas"), 0o755);
});
afterEach(() => rmSync(directory, { recursive: true, force: true }));

/** Runs the script from the delivery workflow's environment, plus `inherited`; returns the `eas` calls in order. */
function easCalls(preview: Record<string, string>, inherited: Record<string, string> = {}): Call[] {
  const env: NodeJS.ProcessEnv = { ...process.env };
  for (const name of VARIABLES) delete env[name];
  const calls = join(directory, "calls");
  rmSync(calls, { force: true });
  const { status } = spawnSync(SCRIPT, {
    shell: true,
    stdio: "inherit",
    timeout: 60_000,
    killSignal: "SIGKILL",
    env: {
      ...env,
      EAS_PROJECT_ID: PROJECT_ID,
      ...inherited,
      PATH: `${directory}${delimiter}${process.env.PATH}`,
      EAS_CALLS: calls,
      EAS_VARIABLES: JSON.stringify(preview),
    },
  });
  expect(status).toBe(0);
  return readFileSync(calls, "utf8").trim().split("\n").map((line) => JSON.parse(line));
}

const STAGING = {
  variant: "staging",
  androidPackage: "com.atseandco.rocelis.staging",
  apiBaseUrl: PREVIEW.API_BASE_URL,
  identityBaseUrl: PREVIEW.IDENTITY_BASE_URL,
  signInReturnUrl: `${PREVIEW.WEB_BASE_URL}/field/sign-in/return`,
  easProjectId: PROJECT_ID,
};

describe("the staging build's command", () => {
  it.each<[string, Record<string, string>]>([
    ["the delivery workflow's environment", {}],
    ["a shell that has the staging variant", { APP_VARIANT: "staging" }],
    ["a shell that has local addresses", { API_BASE_URL: "http://192.168.1.20:5080", IDENTITY_BASE_URL: "not a URL", WEB_BASE_URL: "not a URL" }],
  ])("gives every eas call a config that resolves, from %s", (_name, inherited) => {
    const calls = easCalls(PREVIEW, inherited);
    const resolved = calls.map((call) => resolveAppConfig(call.env));
    expect(resolved.map((config) => config.easProjectId)).toEqual(calls.map(() => PROJECT_ID));
    expect(resolved.at(-1)).toEqual(STAGING);
  });

  it("builds the staging profile, without a prompt, with the variables of the profile's own environment", () => {
    const [exec, build, ...others] = easCalls(PREVIEW);
    expect(others).toEqual([]);
    expect(exec.args.slice(0, 3)).toEqual(["env:exec", "--non-interactive", EAS_JSON.build.staging.environment]);
    expect(build.args).toEqual(["build", "--platform", "android", "--profile", "staging", "--non-interactive", "--no-wait"]);
  });

  it.each(["API_BASE_URL", "IDENTITY_BASE_URL", "WEB_BASE_URL"] as const)(
    "is refused when the preview environment's %s is missing or empty, whatever the shell has",
    (name) => {
      const { [name]: _removed, ...missing } = PREVIEW;
      const inherited = { API_BASE_URL: "https://shell.example.test", IDENTITY_BASE_URL: "https://shell.example.test", WEB_BASE_URL: "https://web.example.test" };
      for (const preview of [missing, { ...PREVIEW, [name]: "" }]) {
        const build = easCalls(preview, inherited).at(-1)!;
        expect(build.args[0]).toBe("build");
        expect(() => resolveAppConfig(build.env)).toThrow(`${name} must be set for the staging variant`);
      }
    },
  );

  it("is the only build command of the delivery workflow, which sets no variant", () => {
    const lines = WORKFLOW.split("\n").filter((line) => !line.trim().startsWith("#"));
    expect(lines.filter((line) => /\beas\b|build:staging/.test(line)).map((line) => line.trim())).toEqual([
      "run: pnpm --filter @saas-btp/mobile run build:staging",
    ]);
    expect(lines.filter((line) => line.includes("APP_VARIANT"))).toEqual([]);
  });
});
