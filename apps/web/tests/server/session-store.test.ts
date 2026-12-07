import { spawn } from "node:child_process";
import { mkdtempSync, readdirSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { createInterface } from "node:readline";
import { fileURLToPath } from "node:url";

import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { openSessionStore, SESSION_LIFETIME_MS, type SessionStore } from "../../src/server/session/store";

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
