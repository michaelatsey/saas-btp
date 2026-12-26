/** @jest-environment node */
import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { dirname, join } from "node:path";

// The Android manifest Expo CLI generates from app.config.ts, plugins included (`expo config --type
// introspect`), as `expo prebuild` writes it: the App Link of the sign-in's return (ADR-ARCH-088), and
// the backup rules that keep the secure store's data on the device (ADR-ARCH-059 decision 14).
const ROOT = join(__dirname, "..");
const VARIABLES = ["APP_VARIANT", "API_BASE_URL", "IDENTITY_BASE_URL", "WEB_BASE_URL", "EAS_PROJECT_ID", "SCREEN_CHECK"];

type Node = { $: Record<string, string> };
type Filter = { $?: Record<string, string>; action: Node[]; category?: Node[]; data?: Node[] };
type Application = Node & { activity: (Node & { "intent-filter"?: Filter[] })[] };

function application(variables: Record<string, string>): Application {
  const env: NodeJS.ProcessEnv = { ...process.env, EXPO_NO_DOTENV: "1", ...variables };
  for (const name of VARIABLES) if (!(name in variables)) delete env[name];
  const cli = require.resolve("expo/bin/cli", { paths: [ROOT] });
  const out = execFileSync(process.execPath, [cli, "config", "--type", "introspect", "--json"], {
    cwd: ROOT,
    env,
    encoding: "utf8",
    timeout: 60_000,
    killSignal: "SIGKILL",
    maxBuffer: 64 * 1024 * 1024,
  });
  return JSON.parse(out)._internal.modResults.android.manifest.manifest.application[0];
}

const webFilters = (app: Application) =>
  app.activity.flatMap((activity) => activity["intent-filter"] ?? []).filter((filter) => filter.data?.some((data) => /^https?$/.test(data.$["android:scheme"])));

const STAGING = {
  APP_VARIANT: "staging",
  API_BASE_URL: "https://api.staging.example.test",
  IDENTITY_BASE_URL: "https://identity.staging.example.test",
  WEB_BASE_URL: "https://app.staging.example.test",
  EAS_PROJECT_ID: "00000000-0000-4000-8000-000000000000",
};

describe("the staging build's manifest", () => {
  let app: Application;
  beforeAll(() => {
    app = application(STAGING);
  }, 70_000);

  it("opens the return's exact address only, as a verified App Link", () => {
    expect(webFilters(app)).toEqual([
      {
        // `data-generated` is Expo's own mark on the filters it writes.
        $: { "android:autoVerify": "true", "data-generated": "true" },
        action: [{ $: { "android:name": "android.intent.action.VIEW" } }],
        category: expect.arrayContaining([
          { $: { "android:name": "android.intent.category.BROWSABLE" } },
          { $: { "android:name": "android.intent.category.DEFAULT" } },
        ]),
        // `android:path` is an exact match; a prefix or a pattern would open the web application's other pages.
        data: [{ $: { "android:scheme": "https", "android:host": "app.staging.example.test", "android:path": "/field/sign-in/return" } }],
      },
    ]);
  });

  it("keeps the secure store out of the cloud backup and of the transfer to another device", () => {
    expect(app.$["android:fullBackupContent"]).toBe("@xml/secure_store_backup_rules");
    expect(app.$["android:dataExtractionRules"]).toBe("@xml/secure_store_data_extraction_rules");
    const resources = join(dirname(require.resolve("expo-secure-store/package.json", { paths: [ROOT] })), "android/src/main/res/xml");
    const excluded = (name: string) => readFileSync(join(resources, `${name}.xml`), "utf8").match(/<exclude domain="sharedpref" path="SecureStore"\s*\/>/g) ?? [];
    expect(excluded("secure_store_backup_rules")).toHaveLength(1);
    // <cloud-backup> and <device-transfer>.
    expect(excluded("secure_store_data_extraction_rules")).toHaveLength(2);
  });
});

it("gives a development build without a web address no web link at all", () => {
  expect(webFilters(application({}))).toEqual([]);
}, 70_000);
