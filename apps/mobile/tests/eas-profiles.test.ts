import { readFileSync } from "node:fs";
import { join } from "node:path";

// The EAS build image installs with the Node and pnpm versions eas.json names, not the repository's
// (Expo's SDK 58 image ships Node 22, below the repository's engines; https://docs.expo.dev/eas/json/,
// https://docs.expo.dev/build-reference/infrastructure/). Each build profile names them, in step with
// the root package.json.
const root = JSON.parse(readFileSync(join(__dirname, "../../../package.json"), "utf8"));
const eas = JSON.parse(readFileSync(join(__dirname, "../eas.json"), "utf8"));

describe("the EAS build profiles", () => {
  const profiles = Object.entries(eas.build) as [string, { node?: string; pnpm?: string }][];

  it("are the development and staging profiles", () => {
    expect(profiles.map(([name]) => name).sort()).toEqual(["development", "staging"]);
  });

  it.each(profiles)("%s installs with the repository's pnpm and a Node its engines accept", (_name, profile) => {
    expect(`pnpm@${profile.pnpm}`).toBe(root.packageManager);
    const minimum = Number(/^>=(\d+)$/.exec(root.engines.node)![1]);
    expect(profile.node).toMatch(/^\d+\.\d+\.\d+$/);
    expect(Number(profile.node!.split(".")[0])).toBeGreaterThanOrEqual(minimum);
  });
});
