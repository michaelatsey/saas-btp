// Another container that holds the session store's write lock, in a thread of its own: a statement of
// node:sqlite blocks the thread it runs on, so the test's own could not release it. Says `held`, waits for
// the test to begin its write (`flags[1]`), keeps the lock `holdMs` more, sets `flags[0]`, then releases.
import { DatabaseSync } from "node:sqlite";
import { parentPort, workerData } from "node:worker_threads";

const { path, holdMs, flags } = workerData;
const db = new DatabaseSync(path, { timeout: 2000 });
db.exec("begin immediate");
parentPort.postMessage("held");
// A test that fails before its write does not keep this thread.
Atomics.wait(flags, 1, 0, 5000);
setTimeout(() => {
  Atomics.store(flags, 0, 1);
  db.exec("commit");
  db.close();
}, holdMs);
