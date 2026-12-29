import { spawn } from "node:child_process";
import { chmodSync, closeSync, mkdtempSync, openSync, readdirSync, readFileSync, rmSync, writeSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { createInterface } from "node:readline";
import { DatabaseSync, StatementSync } from "node:sqlite";
import { fileURLToPath } from "node:url";

import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { BUSY_TIMEOUT_MS, openSessionStore, SESSION_LIFETIME_MS, type SessionStore } from "../../src/server/session/store";

// The BFF's server-side session store (ADR-ARCH-059 decision 6, ADR-ARCH-064): one SQLite file that
// survives a restart and is shared by the old and the new container during a rolling update.

const API_TOKEN = "eyJhbGciOiJFUzI1NiJ9.api-access-token.signature";
const IDENTITY_TOKEN = "eyJhbGciOiJFUzI1NiJ9.identity-access-token.signature";
const REFRESH_TOKEN = "refresh-token-0f9e8d7c6b5a";
const data = {
  api: { value: API_TOKEN, expiresAt: 1_000_000 },
  identity: { value: IDENTITY_TOKEN, expiresAt: 1_000_000 },
  refreshToken: REFRESH_TOKEN,
};

let dir: string;
let file: string;
const opened: SessionStore[] = [];

function open(now?: () => number): SessionStore {
  const store = openSessionStore(file, now && { now });
  opened.push(store);
  return store;
}

beforeEach(() => {
  dir = mkdtempSync(join(tmpdir(), "bff-session-"));
  file = join(dir, "sessions.db");
});

afterEach(() => {
  for (const store of opened.splice(0)) store.close();
  rmSync(dir, { recursive: true, force: true });
});

describe("the session store", () => {
  it("creates a session under a fresh 256-bit identifier and reads it back", () => {
    const store = open();
    const first = store.create(data);
    const second = store.create(data);
    expect(first.id).toMatch(/^[A-Za-z0-9_-]{43}$/);
    expect(Buffer.from(first.id, "base64url")).toHaveLength(32);
    expect(second.id).not.toBe(first.id);
    expect(store.read(first.id)?.data).toEqual(data);
  });

  it("checks that the file can still be used", () => {
    const store = open();
    const { id } = store.create(data);
    expect(() => store.check()).not.toThrow();
    expect(store.read(id)?.data).toEqual(data);
    store.close();
    opened.splice(0);
    expect(() => store.check()).toThrow();
  });

  // Opening a file reads its first page only, where its schema is.
  it("the check refuses a file that opens but whose sessions cannot be read", () => {
    open().close();
    opened.splice(0);
    const handle = openSync(file, "r+");
    writeSync(handle, Buffer.alloc(3 * 4096, 0xff), 0, 3 * 4096, 4096);
    closeSync(handle);
    const store = open();
    expect(() => store.check()).toThrow(/malformed/);
  });

  // SQLite opens a file it may not write to as read-only, without an error. Root may write to any.
  it.skipIf(process.getuid?.() === 0)("the check refuses a file that can be read but not written", () => {
    open().close();
    opened.splice(0);
    chmodSync(file, 0o444);
    const store = open();
    expect(() => store.check()).toThrow(/readonly/);
  });

  // The server is one thread: a check that waited for the lock would hold every other request.
  it("the check passes while the other container writes, without waiting for it", () => {
    const store = open();
    const { id } = store.create(data);
    const other = new DatabaseSync(file);
    other.exec("begin immediate");
    try {
      const start = performance.now();
      expect(() => store.check()).not.toThrow();
      expect(performance.now() - start).toBeLessThan(BUSY_TIMEOUT_MS / 4);
      // A session's write still waits for the lock.
      const write = performance.now();
      expect(() => store.create(data)).toThrow(/locked/);
      expect(performance.now() - write).toBeGreaterThan(BUSY_TIMEOUT_MS * 0.9);
    } finally {
      other.close();
    }
    expect(store.read(id)?.data).toEqual(data);
  });

  // node:sqlite gives SQLite's extended codes: 261 is SQLITE_BUSY_RECOVERY, the other container
  // recovering the write-ahead log; 8 is SQLITE_READONLY.
  it.each([
    [261, false],
    [8, true],
  ])("the check on SQLite's error %i: refused is %s", (errcode, refused) => {
    const store = open();
    const run = vi.spyOn(StatementSync.prototype, "run").mockImplementation(() => {
      throw Object.assign(new Error("from SQLite"), { errcode });
    });
    try {
      if (refused) expect(() => store.check()).toThrow("from SQLite");
      else expect(() => store.check()).not.toThrow();
      expect(run).toHaveBeenCalledOnce();
    } finally {
      run.mockRestore();
    }
  });

  it("updates and deletes a session", () => {
    const store = open();
    const { id } = store.create(data);
    const changed = { ...data, refreshToken: "refresh-token-rotated" };
    expect(store.update(id, changed)).toBe(true);
    expect(store.read(id)?.data).toEqual(changed);
    store.delete(id);
    expect(store.read(id)).toBeUndefined();
    expect(store.update(id, data)).toBe(false);
  });

  it.each(["", "short", "a".repeat(44), "+".repeat(43), "not a session identifier at all, far too long"])(
    "reads no session for the identifier %j",
    (id) => {
      const store = open();
      store.create(data);
      expect(store.read(id)).toBeUndefined();
    },
  );

  it("ends a session 30 days after its creation, ADR-ARCH-044's absolute session", () => {
    let now = 1_700_000_000_000;
    const store = open(() => now);
    const session = store.create(data);
    expect(session.expiresAt).toBe(now + SESSION_LIFETIME_MS);
    expect(SESSION_LIFETIME_MS).toBe(30 * 24 * 60 * 60 * 1000);
    now += SESSION_LIFETIME_MS - 1;
    expect(store.read(session.id)).toBeDefined();
    now += 1;
    expect(store.read(session.id)).toBeUndefined();
    expect(store.update(session.id, data)).toBe(false);
  });

  it("keeps neither the identifier nor a token in the file: the file alone opens no session", () => {
    const store = open();
    const { id } = store.create(data);
    store.close();
    opened.length = 0;
    const bytes = Buffer.concat(readdirSync(dir).map((name) => readFileSync(join(dir, name))));
    for (const secret of [id, API_TOKEN, IDENTITY_TOKEN, REFRESH_TOKEN, "api-access-token", "refresh-token"]) {
      expect(bytes.includes(Buffer.from(secret)), secret).toBe(false);
    }
  });

  it("reads a session after the store is closed and opened again on the same file, as after a restart", () => {
    const before = open();
    const { id } = before.create(data);
    before.close();
    opened.length = 0;
    expect(open().read(id)?.data).toEqual(data);
  });

  it("shares sessions between two stores open on the same file at the same time, as in a rolling update", () => {
    const oldContainer = open();
    const newContainer = open();
    const created = oldContainer.create(data);
    expect(newContainer.read(created.id)?.data).toEqual(data);
    const createdByNew = newContainer.create({ refreshToken: "from-the-new-container" });
    expect(oldContainer.read(createdByNew.id)?.data.refreshToken).toBe("from-the-new-container");
    newContainer.delete(created.id);
    expect(oldContainer.read(created.id)).toBeUndefined();
  });
});

// The lease that serializes a session's refreshes, across the two containers of a rolling update.
describe("a session's refresh lease", () => {
  it("has one holder at a time, across two stores on one file, until it is released or expires", () => {
    let now = 1_700_000_000_000;
    const a = open(() => now);
    const b = open(() => now);
    const { id } = a.create(data);
    expect(a.acquireLease(id, "a", 1000)).toBe(true);
    expect(b.acquireLease(id, "b", 1000)).toBe(false);
    expect(a.holdsLease(id, "a")).toBe(true);
    expect(b.holdsLease(id, "b")).toBe(false);
    a.releaseLease(id, "a");
    expect(b.acquireLease(id, "b", 1000)).toBe(true);
    now += 1000;
    expect(b.holdsLease(id, "b")).toBe(false);
    expect(a.acquireLease(id, "a", 1000)).toBe(true);
  });

  it("lets a former holder write, delete or release nothing", () => {
    let now = 1_700_000_000_000;
    const a = open(() => now);
    const b = open(() => now);
    const { id } = a.create(data);
    a.acquireLease(id, "a", 1000);
    now += 1000;
    b.acquireLease(id, "b", 1000);
    expect(a.completeRefresh(id, "a", { refreshToken: "stale" })).toBe(false);
    expect(a.deleteHeld(id, "a")).toBe(false);
    a.releaseLease(id, "a");
    expect(b.holdsLease(id, "b")).toBe(true);
    expect(b.read(id)?.data).toEqual(data);
    expect(b.completeRefresh(id, "b", { refreshToken: "new" })).toBe(true);
    expect(a.read(id)?.data).toEqual({ refreshToken: "new" });
    expect(a.acquireLease(id, "a", 1000)).toBe(true);
    expect(a.deleteHeld(id, "a")).toBe(true);
    expect(b.read(id)).toBeUndefined();
  });

  it("is waited for no longer than asked while the other container writes, and the next statement waits as before", () => {
    const store = open();
    const { id } = store.create(data);
    const other = new DatabaseSync(file);
    other.exec("begin immediate");
    const waited = (ask: () => unknown) => {
      const from = performance.now();
      expect(ask).toThrow("locked");
      return performance.now() - from;
    };
    expect(waited(() => store.acquireLease(id, "a", 1000, 50))).toBeLessThan(BUSY_TIMEOUT_MS / 2);
    expect(waited(() => store.acquireLease(id, "a", 1000))).toBeGreaterThan(BUSY_TIMEOUT_MS / 2);
    other.close();
    expect(store.acquireLease(id, "a", 1000, 50)).toBe(true);
  });

  // Every wait of a founding's route takes what is left of its time (ADR-ARCH-090 point 6).
  it("is written, given back and read, and its session deleted, without waiting longer than asked", () => {
    let now = 1_700_000_000_000;
    const store = open(() => now);
    const { id } = store.create(data);
    const over = store.create(data);
    store.acquireLease(id, "a", SESSION_LIFETIME_MS * 2);
    const other = new DatabaseSync(file);
    other.exec("begin immediate");
    const waited = (ask: () => unknown) => {
      const from = performance.now();
      expect(ask).toThrow("locked");
      return performance.now() - from;
    };
    /** The shortest of three: the machine can only make a wait longer. */
    const shortest = (ask: () => unknown) => Math.min(waited(ask), waited(ask), waited(ask));
    for (const [wait, most] of [[50, 100], [0, 30], [-1, 30]]) {
      expect(shortest(() => store.completeLiveRefresh(id, "a", data, wait))).toBeLessThan(most);
      expect(shortest(() => store.deleteHeld(id, "a", wait))).toBeLessThan(most);
      expect(shortest(() => store.releaseLease(id, "a", wait))).toBeLessThan(most);
    }
    // A read waits for no writer.
    expect(store.holdsLease(id, "a", 0)).toBe(true);
    expect(store.read(id, 0)?.data).toEqual(data);
    expect(waited(() => store.releaseLease(id, "a"))).toBeGreaterThan(BUSY_TIMEOUT_MS / 2);
    // One that finds an expired session deletes it, so it waits.
    now += SESSION_LIFETIME_MS;
    expect(shortest(() => store.read(over.id, 0))).toBeLessThan(30);
    const asked = shortest(() => store.read(over.id, 50));
    expect(asked).toBeGreaterThan(30);
    expect(asked).toBeLessThan(100);
    expect(waited(() => store.read(over.id))).toBeGreaterThan(BUSY_TIMEOUT_MS / 2);
    other.close();
    expect(store.read(over.id, 50)).toBeUndefined();
  });

  // A founding's write (ADR-ARCH-090 point 6): never under a lease that is over, even when nobody took it.
  it("lets a founding write its tokens only while it lives, taken over or not", () => {
    let now = 1_700_000_000_000;
    const a = open(() => now);
    const b = open(() => now);
    const { id } = a.create(data);
    a.acquireLease(id, "a", 1000);
    now += 999;
    expect(b.completeLiveRefresh(id, "b", { refreshToken: "another's" })).toBe(false);
    expect(a.completeLiveRefresh(id, "a", { refreshToken: "new" })).toBe(true);
    expect(b.read(id)?.data).toEqual({ refreshToken: "new" });
    // Released by the write.
    expect(b.acquireLease(id, "b", 1000)).toBe(true);
    now += 1000;
    expect(b.completeLiveRefresh(id, "b", { refreshToken: "late" })).toBe(false);
    a.acquireLease(id, "a", 1000);
    expect(b.completeLiveRefresh(id, "b", { refreshToken: "late" })).toBe(false);
    expect(a.read(id)?.data).toEqual({ refreshToken: "new" });
    expect(a.holdsLease(id, "a")).toBe(true);
  });

  it("is not given on a session that does not exist or has ended", () => {
    let now = 1_700_000_000_000;
    const store = open(() => now);
    const { id } = store.create(data);
    expect(store.acquireLease("A".repeat(43), "a", 1000)).toBe(false);
    now += SESSION_LIFETIME_MS;
    expect(store.acquireLease(id, "a", 1000)).toBe(false);
  });
});

describe("opening the store", () => {
  it("waits for the other container's lock no longer than what is left, asked again at each statement, then as before", () => {
    const other = new DatabaseSync(file);
    other.exec("pragma journal_mode = wal; begin immediate");
    const from = performance.now();
    expect(() => openSessionStore(file, { waitMs: () => 50 })).toThrow("locked");
    expect(performance.now() - from).toBeLessThan(BUSY_TIMEOUT_MS / 2);
    other.exec("commit");

    const left = vi.fn(() => 50);
    const store = openSessionStore(file, { waitMs: left });
    opened.push(store);
    expect(left.mock.calls.length).toBeGreaterThan(5);
    const { id } = store.create(data);
    other.exec("begin immediate");
    const write = performance.now();
    expect(() => store.update(id, data)).toThrow("locked");
    expect(performance.now() - write).toBeGreaterThan(BUSY_TIMEOUT_MS / 2);
    other.close();
  });
});

describe("a login's row", () => {
  it("is taken once, by the step it was made for, from either container", () => {
    const a = open();
    const b = open();
    const id = a.createLogin("tokens", { state: "s" }, 1000);
    expect(id).toMatch(/^[A-Za-z0-9_-]{43}$/);
    expect(b.takeLogin("completed", id)).toBeUndefined();
    expect(b.takeLogin("tokens", id)).toEqual({ state: "s" });
    expect(a.takeLogin("tokens", id)).toBeUndefined();
    expect(a.takeLogin("tokens", "malformed")).toBeUndefined();
  });

  it("is not taken past its lifetime, and expired rows are swept when another is made", () => {
    let now = 1_700_000_000_000;
    const store = open(() => now);
    const id = store.createLogin("tokens", {}, 1000);
    store.createLogin("tokens", {}, 1000);
    now += 1000;
    expect(store.takeLogin("tokens", id)).toBeUndefined();
    store.createLogin("tokens", {}, 1000);
    const direct = new DatabaseSync(file);
    expect(direct.prepare("select count(*) as rows from logins").get()).toEqual({ rows: 1 });
    direct.close();
  });

  it("keeps neither its identifier nor its content in the file", () => {
    const store = open();
    const id = store.createLogin("tokens", { verifier: "verifier-in-the-clear" }, 1000);
    const bytes = Buffer.concat(readdirSync(dir).map((name) => readFileSync(join(dir, name))));
    for (const secret of [id, "verifier-in-the-clear"]) expect(bytes.includes(secret), secret).toBe(false);
  });
});

// During a rolling update the previous release runs on the same file (ADR-ARCH-064, Consequences).
describe("a file the previous release made", () => {
  const PREVIOUS_SCHEMA = `create table if not exists sessions (
    id_hash blob primary key, created_at integer not null, expires_at integer not null,
    nonce blob not null, data blob not null) strict;
    create index if not exists sessions_expires_at on sessions (expires_at);`;

  it("is opened and extended, and stays usable by that release's statements", () => {
    const previous = new DatabaseSync(file);
    previous.exec(PREVIOUS_SCHEMA);
    const insert = previous.prepare("insert into sessions (id_hash, created_at, expires_at, nonce, data) values (?, ?, ?, ?, ?)");
    const row = [Buffer.alloc(32, 1), 1, Date.now() + 100_000, Buffer.alloc(12), Buffer.alloc(20)] as const;
    insert.run(...row);
    const store = open();
    const { id } = store.create(data);
    insert.run(Buffer.alloc(32, 2), ...row.slice(1));
    expect(previous.prepare("select created_at, expires_at, nonce, data from sessions").all()).toHaveLength(3);
    expect(Number(previous.prepare("update sessions set nonce = ?, data = ? where id_hash = ?").run(row[3], row[4], row[0]).changes)).toBe(1);
    previous.exec(PREVIOUS_SCHEMA);
    previous.close();
    expect(store.acquireLease(id, "a", 1000)).toBe(true);
    // Opened again: the columns are there already.
    expect(open().read(id)?.data).toEqual(data);
  });
});

// Two Node.js processes, as the old and the new container of a rolling update are (O4): the first
// creates a session and stays alive, the second reads it while the first is alive, then the first
// exits and the session is still read.
describe("the session store across processes", () => {
  const child = fileURLToPath(new URL("../support/session-process.mjs", import.meta.url));

  function run(args: string[]) {
    const process_ = spawn(process.execPath, [child, file, ...args], { stdio: ["pipe", "pipe", "pipe"] });
    let stderr = "";
    process_.stderr.on("data", (chunk) => (stderr += chunk));
    const lines = createInterface({ input: process_.stdout });
    const firstLine = new Promise<string>((resolve, reject) => {
      lines.once("line", resolve);
      process_.once("exit", (code) => reject(new Error(`exited ${code} before answering: ${stderr}`)));
    });
    const exited = new Promise<number | null>((resolve) => process_.once("exit", resolve));
    return { process: process_, firstLine, exited };
  }

  it("lets a second process read a session the first created while both are alive, and after the first exits", async () => {
    const creator = run(["create", "refresh-token-of-the-old-container"]);
    const created = await creator.firstLine;
    expect(created).toMatch(/^created [A-Za-z0-9_-]{43}$/);
    const id = created.slice("created ".length);

    expect(creator.process.exitCode).toBeNull();
    const whileAlive = run(["read", id]);
    expect(await whileAlive.firstLine).toBe("found refresh-token-of-the-old-container");
    expect(await whileAlive.exited).toBe(0);
    expect(creator.process.exitCode).toBeNull();

    creator.process.stdin.end("exit\n");
    expect(await creator.exited).toBe(0);

    const afterExit = run(["read", id]);
    expect(await afterExit.firstLine).toBe("found refresh-token-of-the-old-container");
    expect(await afterExit.exited).toBe(0);
  }, 20_000);
});

// The process's store (src/server/session/index.ts) opens again after an open that failed.
describe("the process's store", () => {
  it("recovers after it fails to open on a path it cannot use", async () => {
    const { sessionStore, closeSessionStore } = await import("../../src/server/session");
    vi.stubEnv("API_BASE_URL", "https://api.example.test");
    vi.stubEnv("IDENTITY_BASE_URL", "https://id.example.test");
    try {
      vi.stubEnv("SESSION_DATABASE_PATH", file);
      const { id } = sessionStore().create({ refreshToken: "kept" });
      // A directory cannot be opened as the database.
      vi.stubEnv("SESSION_DATABASE_PATH", dir);
      expect(() => sessionStore()).toThrow();
      vi.stubEnv("SESSION_DATABASE_PATH", file);
      expect(sessionStore().read(id)?.data.refreshToken).toBe("kept");
    } finally {
      closeSessionStore();
      vi.unstubAllEnvs();
    }
  });
});
