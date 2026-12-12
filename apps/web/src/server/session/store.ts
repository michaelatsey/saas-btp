// The BFF's server-side session store (ADR-ARCH-059 decision 6, ADR-ARCH-064): one SQLite file,
// through Node.js's built-in `node:sqlite`, on the deployment's volume. It survives a restart, and
// the old and the new container of a rolling update share it on their one server.
//
// This module imports Node.js builtins only, and no `server-only`: a test runs it in a Node.js
// process of its own (tests/support/session-process.mjs). The server reaches it through
// `./index.ts`, which does import `server-only`.
//
// At rest the file holds neither a session's identifier nor its tokens. The identifier, 32 random
// bytes, lives only in the browser's cookie; a row is keyed by the identifier's SHA-256, and its data
// is encrypted with AES-256-GCM under a key derived from the identifier by HKDF-SHA256. The file
// alone opens no session and yields no token, and no key needs to be kept as a secret.
import { createCipheriv, createDecipheriv, createHash, hkdfSync, randomBytes } from "node:crypto";
import { DatabaseSync } from "node:sqlite";

/** An access token and when it expires, in milliseconds since the epoch. */
export type AccessToken = { value: string; expiresAt: number };

/**
 * What a session holds: the access token for each audience the BFF calls, and the refresh token
 * (ADR-ARCH-057 decision 2). Obtaining and refreshing them is the web sign-in's.
 */
export type SessionData = {
  api?: AccessToken;
  identity?: AccessToken;
  refreshToken?: string;
};

export type Session = { id: string; data: SessionData; createdAt: number; expiresAt: number };

export type SessionStore = {
  /** Creates a session under a new identifier, ending 30 days after now. */
  create(data: SessionData): Session;
  /** The session, or undefined if there is none, it has ended, or the identifier is malformed. */
  read(id: string): Session | undefined;
  /** Replaces the session's data; false if there is no such live session. */
  update(id: string, data: SessionData): boolean;
  delete(id: string): void;
  /**
   * Throws if the sessions cannot be read, or if the file was opened read-only. Never waits for
   * another connection's lock. It writes nothing, so it does not see a volume that is full.
   */
  check(): void;
  close(): void;
};

/** ADR-ARCH-044: a session lasts 30 days from its creation, with no inactivity timeout. */
export const SESSION_LIFETIME_MS = 30 * 24 * 60 * 60 * 1000;

/**
 * How long a statement waits for the other container's lock. `DatabaseSync` is synchronous: a
 * wait blocks this process's event loop, so every statement is a short one of its own
 * (ADR-ARCH-064, Consequences).
 */
export const BUSY_TIMEOUT_MS = 2000;

/** SQLite's primary result code for a lock another connection holds: the low byte of `errcode`. */
const SQLITE_BUSY = 5;

const ID_BYTES = 32;
const ID_PATTERN = /^[A-Za-z0-9_-]{43}$/;
const NONCE_BYTES = 12;
const TAG_BYTES = 16;
const KEY_INFO = "saasbtp-web session v1";

// A change to this table stays readable and writable by the previous release, since both run
// during a rolling update: add columns with defaults, never rename or drop (ADR-ARCH-064).
const SCHEMA = `
  create table if not exists sessions (
    id_hash blob primary key,
    created_at integer not null,
    expires_at integer not null,
    nonce blob not null,
    data blob not null
  ) strict;
  create index if not exists sessions_expires_at on sessions (expires_at);
`;

function idHash(id: string): Buffer {
  return createHash("sha256").update(id, "utf8").digest();
}

function dataKey(id: string): Buffer {
  return Buffer.from(hkdfSync("sha256", Buffer.from(id, "base64url"), Buffer.alloc(0), KEY_INFO, 32));
}

function seal(id: string, hash: Buffer, data: SessionData): { nonce: Buffer; sealed: Buffer } {
  const nonce = randomBytes(NONCE_BYTES);
  const cipher = createCipheriv("aes-256-gcm", dataKey(id), nonce);
  cipher.setAAD(hash);
  const sealed = Buffer.concat([cipher.update(JSON.stringify(data), "utf8"), cipher.final(), cipher.getAuthTag()]);
  return { nonce, sealed };
}

function open(id: string, hash: Buffer, nonce: Uint8Array, sealed: Uint8Array): SessionData | undefined {
  try {
    const bytes = Buffer.from(sealed);
    const decipher = createDecipheriv("aes-256-gcm", dataKey(id), Buffer.from(nonce));
    decipher.setAAD(hash);
    decipher.setAuthTag(bytes.subarray(bytes.length - TAG_BYTES));
    const plain = Buffer.concat([decipher.update(bytes.subarray(0, bytes.length - TAG_BYTES)), decipher.final()]);
    return JSON.parse(plain.toString("utf8")) as SessionData;
  } catch {
    return undefined;
  }
}

type Row = { created_at: number; expires_at: number; nonce: Uint8Array; data: Uint8Array };

export function openSessionStore(path: string, options: { now?: () => number } = {}): SessionStore {
  const now = options.now ?? Date.now;
  const db = new DatabaseSync(path, { timeout: BUSY_TIMEOUT_MS });
  try {
    // WAL lets the other container read while this one writes; both are on one host (ADR-ARCH-064).
    db.exec("pragma journal_mode = wal;");
    db.exec(SCHEMA);
  } catch (error) {
    db.close();
    throw error;
  }

  const insert = db.prepare("insert into sessions (id_hash, created_at, expires_at, nonce, data) values (?, ?, ?, ?, ?)");
  const select = db.prepare("select created_at, expires_at, nonce, data from sessions where id_hash = ?");
  const replace = db.prepare("update sessions set nonce = ?, data = ? where id_hash = ? and expires_at > ?");
  const remove = db.prepare("delete from sessions where id_hash = ?");
  const sweep = db.prepare("delete from sessions where expires_at <= ?");
  const readable = db.prepare("select data from sessions limit 1");
  const writable = db.prepare("delete from sessions where false");

  return {
    create(data) {
      const at = now();
      sweep.run(at);
      const id = randomBytes(ID_BYTES).toString("base64url");
      const hash = idHash(id);
      const { nonce, sealed } = seal(id, hash, data);
      const expiresAt = at + SESSION_LIFETIME_MS;
      insert.run(hash, at, expiresAt, nonce, sealed);
      return { id, data, createdAt: at, expiresAt };
    },

    read(id) {
      if (!ID_PATTERN.test(id)) return undefined;
      const hash = idHash(id);
      const row = select.get(hash) as Row | undefined;
      if (!row) return undefined;
      if (row.expires_at <= now()) {
        remove.run(hash);
        return undefined;
      }
      const data = open(id, hash, row.nonce, row.data);
      return data && { id, data, createdAt: row.created_at, expiresAt: row.expires_at };
    },

    update(id, data) {
      if (!ID_PATTERN.test(id)) return false;
      const hash = idHash(id);
      const { nonce, sealed } = seal(id, hash, data);
      return Number(replace.run(nonce, sealed, hash, now()).changes) > 0;
    },

    delete(id) {
      if (ID_PATTERN.test(id)) remove.run(idHash(id));
    },

    check() {
      // A read of the table, since opening reads the schema only; then a write that changes nothing,
      // since SQLite opens a file this process may not write to as read-only without an error, where
      // a read succeeds and so does `begin immediate`. Neither waits for a lock: the server is one
      // thread, so waiting would hold every other request.
      db.exec("pragma busy_timeout = 0;");
      try {
        readable.get();
        writable.run();
      } catch (error) {
        // The other container is writing: the file is in use, so usable.
        if (((error as { errcode?: number }).errcode ?? 0) % 256 === SQLITE_BUSY) return;
        throw error;
      } finally {
        db.exec(`pragma busy_timeout = ${BUSY_TIMEOUT_MS};`);
      }
    },

    close() {
      db.close();
    },
  };
}
