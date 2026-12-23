import { spawn } from "node:child_process";
import { existsSync, mkdtempSync, rmSync, writeSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { createInterface } from "node:readline";
import { DatabaseSync } from "node:sqlite";
import { fileURLToPath } from "node:url";

import { afterEach, beforeEach, describe, expect, it } from "vitest";

import { openSessionStore, type SessionStore, signInBucket } from "../../src/server/session/store";
import { keyPair, KEYS } from "../support/sign-in";

// The limit on the sign-ins one address starts, and the bound on the transactions kept (ADR-ARCH-086
// decision 2). The clock is the test's own: it moves only when a test says so.

const HOUR = 60 * 60 * 1000;
const T0 = 1_700_000_000_000;
const A = 65_535;
const TRANSACTIONS = 20_000;

let dir: string;
let file: string;
let now: number;
let store: SessionStore;
let direct: DatabaseSync;

function openIn(parent: string) {
  dir = mkdtempSync(join(parent, "bff-starts-"));
  file = join(dir, "sessions.db");
  now = T0;
  store = openSessionStore(file, { now: () => now });
  direct = new DatabaseSync(file);
}

// Tens of thousands of commits: in memory where the machine has such a directory, the rules being the same.
beforeEach(() => openIn(existsSync("/dev/shm") ? "/dev/shm" : tmpdir()));

function close() {
  direct.close();
  store.close();
  rmSync(dir, { recursive: true, force: true });
}
afterEach(close);

const start = (bucket: number, from = store) => from.startLogin({ state: "s" }, HOUR, bucket);
const count = (where = "true") => Number(direct.prepare(`select count(*) as n from logins where ${where}`).get()!.n);

function startAll(bucket: number, times: number): string[] {
  return Array.from({ length: times }, () => {
    const started = start(bucket);
    if (!("id" in started)) throw new Error("refused");
    return started.id;
  });
}

/** Rows made directly: `kind` marks them, `expiresAt` is an SQL expression of the row's number `n`. */
function fill(rows: number, expiresAt: string, isTransaction: 0 | 1) {
  direct.exec(`with recursive r(n) as (select 1 union all select n + 1 from r where n < ${rows})
    insert into logins (id_hash, expires_at, nonce, data, is_transaction)
    select randomblob(32), ${expiresAt}, randomblob(12), randomblob(300), ${isTransaction} from r`);
}

describe("the sign-ins one address starts", () => {
  it("are 200 at once, then one every 18 seconds", () => {
    startAll(A, 200);
    expect(start(A)).toEqual({ retryAfterMs: 18_000 });
    expect(start(A - 1)).toHaveProperty("id");
    now += 17_999;
    expect(start(A)).toEqual({ retryAfterMs: 1 });
    now += 1;
    startAll(A, 1);
    expect(start(A)).toEqual({ retryAfterMs: 18_000 });
    // A whole hour without one gives the 200 back, and no more.
    now += HOUR;
    startAll(A, 200);
    expect(start(A)).toEqual({ retryAfterMs: 18_000 });
  });

  it("are at most 400 in any hour", () => {
    let admitted = 0;
    for (const end = T0 + HOUR; now < end; now += 1000) while ("id" in start(A)) admitted += 1;
    expect(admitted).toBe(399);
  });

  it("leave nothing behind when refused", () => {
    startAll(A, 200);
    const before = direct.prepare("select * from sign_in_starts").all();
    start(A);
    expect(count()).toBe(200);
    expect(direct.prepare("select * from sign_in_starts").all()).toEqual(before);
  });

  it("are refused for 18 seconds at most when the clock went back, by hours or by a second", () => {
    for (const back of [24 * HOUR, 1000]) {
      startAll(A, 200);
      now -= back;
      expect(start(A)).toEqual({ retryAfterMs: 18_000 });
      // What was given back is one start, not the 200.
      now += 18_000;
      startAll(A, 1);
      expect(start(A)).toEqual({ retryAfterMs: 18_000 });
      now += HOUR;
    }
  });

  it.each([
    ["evicted by the others", false],
    ["evicted, once some have been called back", true],
  ])("stay counted when their transactions are gone: %s", { timeout: 120_000 }, (_, calledBack) => {
    const own = startAll(A, 200);
    if (calledBack) for (const id of own.slice(0, 150)) expect(store.takeLogin("transaction", id)).toEqual({ state: "s" });
    // Enough of them that, whatever is called back, 20,000 stay in progress and evict all of A's.
    let kept = 0;
    for (let bucket = 0; kept < TRANSACTIONS; bucket++) {
      const started = start(bucket);
      if (!("id" in started)) throw new Error(`bucket ${bucket} refused`);
      if (calledBack && bucket % 10 === 0) expect(store.takeLogin("transaction", started.id)).toEqual({ state: "s" });
      else kept += 1;
    }
    expect(count()).toBe(TRANSACTIONS);
    for (const id of own) expect(store.readLogin("transaction", id)).toBeUndefined();
    expect(now).toBe(T0);
    expect(start(A)).toEqual({ retryAfterMs: 18_000 });
    now += 18_000;
    startAll(A, 1);
    expect(start(A)).toEqual({ retryAfterMs: 18_000 });
  });
});

describe("two containers on one file", () => {
  it("admit 200 between them at one instant", async () => {
    const script = fileURLToPath(new URL("../support/session-process.mjs", import.meta.url));
    const children = [0, 1].map(() => {
      const child = spawn(process.execPath, [script, file, "start", String(A), "200", String(T0)], { stdio: ["pipe", "pipe", "inherit"] });
      const lines = createInterface({ input: child.stdout })[Symbol.asyncIterator]();
      return { child, next: async () => (await lines.next()).value as string };
    });
    try {
      expect(await Promise.all(children.map(({ next }) => next()))).toEqual(["ready", "ready"]);
      for (const { child } of children) child.stdin.write("go\n");
      const admitted = (await Promise.all(children.map(({ next }) => next()))).map((line) => Number(line.replace("admitted ", "")));
      expect(admitted[0] + admitted[1]).toBe(200);
      expect(count()).toBe(200);
    } finally {
      for (const { child } of children) child.kill();
    }
  });
});

describe("the bucket of an address", () => {
  const { privateKey } = KEYS;

  it("is one of 65,536, the same under one key, another under another", () => {
    const addresses = Array.from({ length: 200 }, (_, index) => `198.51.100.${index}`);
    const buckets = addresses.map((address) => signInBucket(address, privateKey));
    for (const bucket of buckets) expect(Number.isInteger(bucket) && bucket >= 0 && bucket < 65_536).toBe(true);
    expect(addresses.map((address) => signInBucket(address, privateKey))).toEqual(buckets);
    const other = keyPair().privateKey;
    expect(addresses.map((address) => signInBucket(address, other))).not.toEqual(buckets);
  });

  it("is shared by two addresses that collide, and by no two that do not", () => {
    const byBucket = new Map<number, string>();
    let pair: [string, string] | undefined;
    for (let index = 0; pair === undefined; index++) {
      const address = `2001:db8::${index.toString(16)}`;
      const former = byBucket.get(signInBucket(address, privateKey));
      if (former) pair = [former, address];
      byBucket.set(signInBucket(address, privateKey), address);
    }
    const [first, second] = pair.map((address) => signInBucket(address, privateKey));
    startAll(first, 200);
    expect(start(second)).toEqual({ retryAfterMs: 18_000 });
    startAll((first + 1) % 65_536, 200);
  });
});

describe("full tables", () => {
  beforeEach(() => {
    // The deployment's file is on a disk: so is this one, for its timings.
    close();
    openIn(tmpdir());
    fill(TRANSACTIONS, `${T0} + 1000 + n`, 1);
    direct.exec("with recursive r(n) as (select 0 union all select n + 1 from r where n < 65535) insert into sign_in_starts select n, 0 from r");
  });

  const everything = () =>
    direct
      .prepare("select hex(id_hash) as id, expires_at, hex(nonce) as nonce, hex(data) as data, is_transaction from logins order by id_hash")
      .all()
      .map((row) => JSON.stringify(row));

  it("are left as they were by an insert that fails after the eviction", () => {
    const tokens = store.createLogin("tokens", { refreshToken: "r" }, HOUR);
    const completed = store.createLogin("completed", { sessionId: "s" }, HOUR);
    fill(10, `${T0} - n`, 1);
    const before = everything();
    direct.exec("create trigger refuse before insert on logins begin select raise(abort, 'forced'); end");
    expect(() => start(A)).toThrow("forced");
    expect(everything()).toEqual(before);
    expect(direct.prepare("select clear_at from sign_in_starts where bucket = ?").get(A)).toEqual({ clear_at: 0 });

    // The store serves on, and the eviction it undid is done by the next start: the oldest goes.
    direct.exec("drop trigger refuse");
    startAll(A, 1);
    expect(count("is_transaction = 1")).toBe(TRANSACTIONS);
    expect(count(`expires_at = ${T0} + 1001`)).toBe(0);
    expect(count(`expires_at = ${T0} + 1002`)).toBe(1);
    expect(store.readLogin("tokens", tokens)).toEqual({ refreshToken: "r" });
    expect(store.readLogin("completed", completed)).toEqual({ sessionId: "s" });
  });

  it("evict transactions only, however old the other rows", () => {
    fill(500, `${T0} + 1`, 0);
    startAll(A, 5);
    expect(count("is_transaction = 0")).toBe(500);
    expect(count("is_transaction = 1")).toBe(TRANSACTIONS);
  });

  it("are swept 1,000 expired rows at a time, in one short transaction", () => {
    const timed = (bucket: number) => {
      const from = performance.now();
      startAll(bucket, 1);
      return performance.now() - from;
    };
    const report = (what: string, times: number[]) => {
      times.sort((x, y) => x - y);
      const [median, p95, max] = [0.5, 0.95, 1].map((part) => times[Math.min(times.length - 1, Math.floor(times.length * part))].toFixed(1));
      writeSync(1, `A start on full tables, ${what}: median ${median} ms, p95 ${p95} ms, max ${max} ms.\n`);
      return Number(median);
    };
    const runs = 40;
    report("no expired row", Array.from({ length: 200 }, (_, n) => timed(1000 + n)));
    fill(runs * 1000, `${T0} - n`, 0);
    const swept = Array.from({ length: runs }, (_, bucket) => {
      const before = count("is_transaction = 0");
      const took = timed(bucket);
      expect(count("is_transaction = 0")).toBe(before - 1000);
      return took;
    });
    // Far above what is measured, since the machine may be loaded: the figures are the ones to read.
    expect(report("1,000 expired rows swept", swept)).toBeLessThan(200);

    fill(1500, `${T0} - n`, 0);
    store.createLogin("tokens", {}, HOUR);
    expect(count(`expires_at <= ${T0}`)).toBe(500);
  });
});

describe("the former release on the same file, during a rolling update", () => {
  // Its statements, which name their columns.
  const INSERT = "insert into logins (id_hash, expires_at, nonce, data) values (?, ?, ?, ?)";
  const TAKE = "delete from logins where id_hash = ? returning expires_at, nonce, data";
  const SWEEP = "delete from logins where expires_at <= ?";
  const blob = (seed: number) => Buffer.alloc(32, seed);

  it("reads and writes the file this release has opened, and its rows expire as before", () => {
    close();
    dir = mkdtempSync(join(tmpdir(), "bff-starts-"));
    file = join(dir, "sessions.db");
    direct = new DatabaseSync(file);
    direct.exec(`
      create table logins (id_hash blob primary key, expires_at integer not null, nonce blob not null, data blob not null) strict;
      create index logins_expires_at on logins (expires_at);`);
    direct.prepare(INSERT).run(blob(1), T0 + 500, blob(9), blob(9));
    now = T0;
    store = openSessionStore(file, { now: () => now });

    direct.prepare(INSERT).run(blob(2), T0 + 500, blob(9), blob(9));
    fill(TRANSACTIONS, `${T0} + 1000 + n`, 1);
    startAll(A, 3);
    // Its transactions are not marked: neither counted in the bound nor evicted by it.
    expect(count("is_transaction = 0")).toBe(2);
    expect(count("is_transaction = 1")).toBe(TRANSACTIONS);
    expect(direct.prepare(TAKE).get(blob(1))).toMatchObject({ expires_at: T0 + 500 });

    now += 500;
    startAll(A, 1);
    expect(count("is_transaction = 0")).toBe(0);
    expect(Number(direct.prepare(SWEEP).run(T0 + 2 * HOUR).changes)).toBe(TRANSACTIONS);
  });

  it("starts a sign-in this release finishes", () => {
    const [id] = startAll(A, 1);
    // As the former release's insert leaves it.
    direct.exec("update logins set is_transaction = 0");
    expect(store.takeLogin("transaction", id)).toEqual({ state: "s" });
  });
});
