import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

import { describe, expect, it } from "vitest";

import { hardCodedColours } from "../support/colours";

const SRC = fileURLToPath(new URL("../../src", import.meta.url));

// Files allowed a hard-coded colour, each with its reason.
const EXCEPTIONS: Record<string, string> = {
  "components/ui/sheet.tsx": "the shade behind the phone's menu, as shadcn/ui ships it (ADR-ARCH-093)",
  "components/ui/dialog.tsx": "the shade behind a dialog, as shadcn/ui ships it (ADR-ARCH-093)",
};

// The installed theme's own blocks in the stylesheet: their values are the item's, checked by
// single-source.test.ts. The rest of the stylesheet is scanned like any source.
const ITEM_BLOCKS = /^(?::root|\.dark|@theme inline) \{[\s\S]*?^\}/gm;

function sources(dir: string): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((e) =>
    e.isDirectory() ? sources(join(dir, e.name)) : /\.(tsx?|css)$/.test(e.name) ? [join(dir, e.name)] : [],
  );
}

function scanned(file: string): string {
  const text = readFileSync(file, "utf8");
  return file.endsWith(".css") ? text.replace(ITEM_BLOCKS, "") : text;
}

describe("no screen bypasses the theme", () => {
  it("uses no Tailwind palette colour or arbitrary colour value in src/", () => {
    const found = sources(SRC)
      .filter((file) => !(file.slice(SRC.length + 1) in EXCEPTIONS))
      .flatMap((file) => hardCodedColours(scanned(file)).map((line) => `${file}: ${line.trim()}`));
    expect(found).toEqual([]);
  });

  it("scans the stylesheet outside the installed theme's blocks", () => {
    const css = `${readFileSync(join(SRC, "app/globals.css"), "utf8")}\n@layer base {\n  body {\n    @apply bg-red-500;\n  }\n}\n`;
    expect(hardCodedColours(css.replace(ITEM_BLOCKS, ""))).toEqual(["    @apply bg-red-500;"]);
  });

  it("catches the forms it forbids", () => {
    for (const line of ['className="text-green-700"', 'className="bg-white"', 'className="bg-[#0a0a0a]"', 'className="ring-[oklch(0.5_0_0)]"']) {
      expect(hardCodedColours(line), line).toHaveLength(1);
    }
    for (const line of ['style={{ color: "#fff" }}', 'style={{ background: "oklch(0.5 0 0)" }}', 'className="bg-[color-mix(in_oklch,#fff,red)]"', 'className="bg-[red]"', 'className="text-[rebeccapurple]"', 'style={{ color: "red" }}', "@apply bg-red-500 text-white;"]) {
      expect(hardCodedColours(line), line).toHaveLength(1);
    }
    // A mix of the theme's own colours is the theme's.
    for (const line of ['className="bg-success text-success-foreground"', 'className="border-input ring-ring"', 'className="hover:bg-[color-mix(in_oklch,var(--secondary),var(--foreground)_5%)]"']) {
      expect(hardCodedColours(line), line).toEqual([]);
    }
  });
});
