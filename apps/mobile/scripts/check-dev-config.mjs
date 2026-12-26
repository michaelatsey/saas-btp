// Expo CLI's own evaluation of app.config.ts (through tsx), with no dotenv file loaded
// (EXPO_NO_DOTENV=1, https://docs.expo.dev/guides/environment-variables/), as an EAS build of the
// development profile evaluates it: with no variable set, `extra` holds the development defaults of
// config/resolve.ts; with the addresses set, it holds those. Fails otherwise.
import { execFileSync } from "node:child_process";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
const VARIABLES = ["APP_VARIANT", "API_BASE_URL", "IDENTITY_BASE_URL", "WEB_BASE_URL", "EAS_PROJECT_ID", "SCREEN_CHECK"];

function config(extraEnv) {
  const env = { ...process.env, EXPO_NO_DOTENV: "1", ...extraEnv };
  for (const name of VARIABLES) if (!(name in extraEnv)) delete env[name];
  const out = execFileSync("expo", ["config", "--type", "public", "--json"], { cwd: root, env, encoding: "utf8" });
  return JSON.parse(out);
}

function expectEqual(label, actual, expected) {
  if (JSON.stringify(actual) !== JSON.stringify(expected)) {
    console.error(`check:dev-config: ${label}: expected ${JSON.stringify(expected)}, got ${JSON.stringify(actual)}`);
    process.exit(1);
  }
  console.log(`check:dev-config: ${label}: ${JSON.stringify(actual)}`);
}

const defaults = config({});
expectEqual("no variable set", [defaults.android?.package, defaults.extra?.apiBaseUrl, defaults.extra?.identityBaseUrl], [
  "com.atseandco.rocelis.dev",
  "http://127.0.0.1:5080",
  "http://127.0.0.1:5081",
]);
expectEqual("no variable set, platforms", defaults.platforms, ["android"]);
expectEqual("no variable set, name", defaults.name, "SaaS BTP développement");

const set = config({ API_BASE_URL: "http://192.168.1.20:5080", IDENTITY_BASE_URL: "http://192.168.1.20:5081" });
expectEqual("addresses set", [set.extra?.apiBaseUrl, set.extra?.identityBaseUrl], ["http://192.168.1.20:5080", "http://192.168.1.20:5081"]);
expectEqual("no variable set, sign-in return", [defaults.extra?.signInReturnUrl, defaults.android?.intentFilters], [undefined, undefined]);

const signIn = config({ IDENTITY_BASE_URL: "https://identity.example.test", WEB_BASE_URL: "https://app.example.test" });
expectEqual("web address set, sign-in return", signIn.extra?.signInReturnUrl, "https://app.example.test/field/sign-in/return");
