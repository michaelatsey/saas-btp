import { execFileSync } from "node:child_process";
import { cpSync, mkdtempSync, readdirSync, readFileSync, rmSync, symlinkSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

const ROOT = join(__dirname, "..");
const VARIABLES = ["APP_VARIANT", "API_BASE_URL", "IDENTITY_BASE_URL", "WEB_BASE_URL", "EAS_PROJECT_ID", "SCREEN_CHECK"];

/**
 * The `MainActivity.kt` a build of app.config.ts gets: Expo CLI's own `prebuild`, run offline on a copy
 * of the configuration in a temporary directory. It is generated, never committed (CLAUDE.md).
 */
export function generatedActivity(): string {
  const project = mkdtempSync(join(tmpdir(), "generated-activity-"));
  try {
    for (const path of ["app.config.ts", "package.json", "config", "src/config"]) cpSync(join(ROOT, path), join(project, path), { recursive: true });
    symlinkSync(join(ROOT, "node_modules"), join(project, "node_modules"));
    const env: NodeJS.ProcessEnv = { ...process.env, CI: "1", EXPO_NO_DOTENV: "1", EXPO_NO_TELEMETRY: "1", EXPO_OFFLINE: "1" };
    for (const name of VARIABLES) delete env[name];
    const cli = require.resolve("expo/bin/cli", { paths: [ROOT] });
    execFileSync(process.execPath, [cli, "prebuild", "--platform", "android", "--no-install"], {
      cwd: project,
      env,
      encoding: "utf8",
      stdio: "pipe",
      timeout: 60_000,
      killSignal: "SIGKILL",
    });
    const sources = join(project, "android/app/src/main/java");
    const activity = readdirSync(sources, { recursive: true, encoding: "utf8" }).filter((path) => path.endsWith("MainActivity.kt"));
    if (activity.length !== 1) throw new Error(`One MainActivity.kt expected, ${activity.length} generated.`);
    return readFileSync(join(sources, activity[0]), "utf8");
  } finally {
    rmSync(project, { recursive: true, force: true });
  }
}
