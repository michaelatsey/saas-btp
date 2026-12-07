// A Node.js process of its own around the session store, for the test that two processes share one
// database file, as the old and the new container do during Coolify's rolling update
// (tests/server/session-store.test.ts, ADR-ARCH-064). Node.js 24 strips the store's types itself:
// `store.ts` imports Node.js builtins only.
//
//   node session-process.mjs <database> create <refresh token>
//     creates a session, prints `created <id>`, then stays open until its stdin closes or reads
//     `exit`.
//   node session-process.mjs <database> read <id>
//     prints `found <refresh token>` or `none`, then exits.
import { createInterface } from "node:readline";

import { openSessionStore } from "../../src/server/session/store.ts";

const [database, command, argument] = process.argv.slice(2);
const store = openSessionStore(database);

if (command === "create") {
  const session = store.create({ refreshToken: argument });
  process.stdout.write(`created ${session.id}\n`);
  const lines = createInterface({ input: process.stdin });
  const end = () => {
    store.close();
    process.exit(0);
  };
  lines.on("line", (line) => line.trim() === "exit" && end());
  lines.on("close", end);
} else if (command === "read") {
  const session = store.read(argument);
  process.stdout.write(session ? `found ${session.data.refreshToken}\n` : "none\n");
  store.close();
} else {
  process.stderr.write(`unknown command: ${command}\n`);
  process.exit(2);
}
