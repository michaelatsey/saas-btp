// Loaded by preview.mjs in each Node.js process of Next.js (`--import`), so that none opens a `.env` file, whose values may
// be secrets or another host's address. Next.js has no option for it: its reader, `@next/env`, asks `fs.statSync` for each
// file and passes over one that is not there. tests/support/preview.test.ts fails if an upgrade changes that.
import fs from "node:fs";

const { statSync } = fs;

fs.statSync = /** @type {typeof statSync} */ (
  (path, options) => {
    if (/(^|[\\/])\.env(\.[^\\/]*)?$/.test(String(path))) throw Object.assign(new Error(`ENOENT: hidden by preview.mjs, stat '${path}'`), { code: "ENOENT" });
    return statSync(path, options);
  }
);
