import { execFileSync } from "node:child_process";
import { join } from "node:path";

// The Expo project belongs to the publisher's Expo Organization from its creation: EAS CLI creates
// the project, its signing key and its builds under the account the app config's `owner` names
// (https://docs.expo.dev/accounts/account-types/). The config is resolved by Expo CLI itself, as EAS
// CLI resolves it, for each variant, with no dotenv file loaded.
const OWNER = "atseandco";
const ROOT = join(__dirname, "..");
const VARIABLES = ["APP_VARIANT", "API_BASE_URL", "IDENTITY_BASE_URL", "WEB_BASE_URL", "EAS_PROJECT_ID", "SCREEN_CHECK"];
// Jest cannot interrupt a synchronous call: past this bound the child is killed and execFileSync
// throws, so a stalled `expo config` fails the test instead of hanging CI. SIGKILL, because a
// child that handles the default SIGTERM and does not exit keeps execFileSync waiting
// (https://nodejs.org/api/child_process.html, child_process.execFileSync).
const CLI_TIMEOUT_MS = 60_000;

function resolvedConfig(variables: Record<string, string>): { owner?: unknown; extra?: { variant?: unknown } } {
  const env: NodeJS.ProcessEnv = { ...process.env, EXPO_NO_DOTENV: "1", ...variables };
  for (const name of VARIABLES) if (!(name in variables)) delete env[name];
  const cli = require.resolve("expo/bin/cli", { paths: [ROOT] });
  const out = execFileSync(process.execPath, [cli, "config", "--type", "public", "--json"], {
    cwd: ROOT,
    env,
    encoding: "utf8",
    timeout: CLI_TIMEOUT_MS,
    killSignal: "SIGKILL",
  });
  return JSON.parse(out);
}

const VARIANTS: [string, Record<string, string>][] = [
  ["development", {}],
  [
    "staging",
    {
      APP_VARIANT: "staging",
      API_BASE_URL: "https://api.staging.example.test",
      IDENTITY_BASE_URL: "https://identity.staging.example.test",
      WEB_BASE_URL: "https://app.staging.example.test",
      EAS_PROJECT_ID: "00000000-0000-4000-8000-000000000000",
    },
  ],
];

describe("the Expo project's owner", () => {
  it.each(VARIANTS)("is the publisher's organization in the %s variant", (variant, variables) => {
    const config = resolvedConfig(variables);
    expect(config.extra?.variant).toBe(variant);
    expect(config.owner).toBe(OWNER);
  });
});
