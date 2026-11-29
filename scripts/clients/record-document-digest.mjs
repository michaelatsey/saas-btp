// Writes the SHA-256 of an OpenAPI document next to the client generated from it.
// Usage: node record-document-digest.mjs <document> <output>
//
// The digest is part of the generated output: any byte change to the document changes a
// committed file, so a document changed without regenerating its client fails the check
// of scripts/ci/check-clients.sh even when the generated code would be identical.
import { createHash } from "node:crypto";
import { readFileSync, writeFileSync } from "node:fs";

const [document, output] = process.argv.slice(2);
if (!document || !output) {
  console.error("usage: record-document-digest.mjs <document> <output>");
  process.exit(2);
}
const digest = createHash("sha256").update(readFileSync(document)).digest("hex");
writeFileSync(output, `${digest}\n`);
