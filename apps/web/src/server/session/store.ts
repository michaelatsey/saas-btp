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
import { createCipheriv, createDecipheriv, createHash, createHmac, hkdfSync, type KeyObject, randomBytes } from "node:crypto";
import { DatabaseSync, type StatementSync } from "node:sqlite";

/** An access token and when it expires, in milliseconds since the epoch. */
export type AccessToken = { value: string; expiresAt: number };

/**
 * What a session holds: the access token for each audience the BFF calls, and the refresh token
 * (ADR-ARCH-057 decision 2). ../bff/sign-in.ts obtains them, ../bff/refresh.ts refreshes them.
 */
export type SessionData = {
  api?: AccessToken;
  identity?: AccessToken;
  refreshToken?: string;
};

export type Session = { id: string; data: SessionData; createdAt: number; expiresAt: number };

/**
 * The rows a sign-in keeps in turn: the login transaction until the callback, the tokens until the
 * session is created, then the session's identifier for a last step asked again.
 */
export type LoginStep = "transaction" | "tokens" | "completed";

/**
 * A last argument `waitMs` is how long the call waits for the other container's lock at most, never more than
 * `BUSY_TIMEOUT_MS`, which is the wait without it; the call then throws.
 */
export type SessionStore = {
  /** Creates a session under a new identifier, ending 30 days after now. */
  create(data: SessionData): Session;
  /** The session, or undefined if there is none, it has ended, or the identifier is malformed. */
  read(id: string, waitMs?: number): Session | undefined;
  /** Replaces the session's data; false if there is no such live session. */
  update(id: string, data: SessionData): boolean;
  delete(id: string): void;
  /**
   * Takes the session's refresh lease for `lifetimeMs`; false while another holder has it, or if there
   * is no such live session. It serializes the refreshes of a session between the containers of a
   * rolling update, which a lock in memory would not (ADR-ARCH-064, Consequences).
   */
  acquireLease(id: string, holder: string, lifetimeMs: number, waitMs?: number): boolean;
  /** Whether the holder still has the lease, not expired. */
  holdsLease(id: string, holder: string, waitMs?: number): boolean;
  /**
   * What a holder does with the session, each in one statement that requires that nobody has taken
   * the lease over: replacing the data and releasing the lease; deleting the session; releasing the
   * lease. False, and nothing changed, for a former holder.
   */
  completeRefresh(id: string, holder: string, data: SessionData): boolean;
  /**
   * As `completeRefresh`, but only while the lease lives: false, and nothing changed, once it has expired,
   * even when nobody has taken it over (a founding's rule, ADR-ARCH-090 point 6).
   */
  completeLiveRefresh(id: string, holder: string, data: SessionData, waitMs?: number): boolean;
  deleteHeld(id: string, holder: string, waitMs?: number): boolean;
  releaseLease(id: string, holder: string, waitMs?: number): boolean;
  /**
   * Starts a sign-in: keeps its transaction for `lifetimeMs` and gives its identifier, or, when the
   * address's `bucket` (`signInBucket`) is past its limit, keeps nothing and gives the time to wait
   * (ADR-ARCH-086 decision 2). Throws, nothing changed, when the store fails.
   */
  startLogin(data: object, lifetimeMs: number, bucket: number): { id: string } | { retryAfterMs: number };
  /** Keeps a later step of a sign-in for `lifetimeMs`, and gives its identifier: a new one, unless `id` is given. */
  createLogin(step: Exclude<LoginStep, "transaction">, data: object, lifetimeMs: number, id?: string): string;
  /** Takes the row out, so that it serves once; undefined if there is none for that step. */
  takeLogin(step: LoginStep, id: string): unknown;
  /** Reads the row and leaves it there. */
  readLogin(step: LoginStep, id: string): unknown;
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
 * wait blocks this process's event loop, so every statement is a short one of its own, but for the start
 * of a sign-in and the write of a founding's tokens, each one transaction of a few bounded statements
 * (ADR-ARCH-064, Consequences; ADR-ARCH-086 decision 2; ADR-ARCH-090 point 6).
 */
export const BUSY_TIMEOUT_MS = 2000;

/** Each start of a sign-in costs its bucket this time, up to an hour ahead: 200 at once, then one every 18 s. */
const START_COST_MS = 18_000;
const START_WINDOW_MS = 60 * 60 * 1000;
/** The login transactions kept: past it, the oldest go. */
const MAX_TRANSACTIONS = 20_000;
/** The expired rows of `logins` one write removes at most, so that none holds the lock for long. */
const SWEEP_ROWS = 1000;

/** SQLite's primary result code for a lock another connection holds: the low byte of `errcode`. */
const SQLITE_BUSY = 5;

const ID_BYTES = 32;
const ID_PATTERN = /^[A-Za-z0-9_-]{43}$/;
const NONCE_BYTES = 12;
const TAG_BYTES = 16;
const KEY_INFO = "saasbtp-web session v1";
const STARTS_KEY_INFO = "saasbtp-web sign-in starts v1";

// A change to this table stays readable and writable by the previous release, since both run
// during a rolling update: add columns with defaults, never rename or drop (ADR-ARCH-064).
const SCHEMA = [
  `create table if not exists sessions (
    id_hash blob primary key,
    created_at integer not null,
    expires_at integer not null,
    nonce blob not null,
    data blob not null
  ) strict`,
  "create index if not exists sessions_expires_at on sessions (expires_at)",
  `create table if not exists logins (
    id_hash blob primary key,
    expires_at integer not null,
    nonce blob not null,
    data blob not null
  ) strict`,
  "create index if not exists logins_expires_at on logins (expires_at)",
  `create table if not exists sign_in_starts (
    bucket integer primary key,
    clear_at integer not null
  ) strict`,
];

// Added after a table's first release, so with defaults: the previous release names its columns in
// every statement, and neither reads nor writes these.
const ADDED_COLUMNS = {
  sessions: { lease_until: "integer not null default 0", lease_holder: "text not null default ''" },
  // 1 for a transaction `startLogin` keeps, the only rows its bound counts and removes.
  logins: { is_transaction: "integer not null default 0" },
};
const ADDED_INDEX = "create index if not exists logins_transactions on logins (expires_at) where is_transaction = 1;";

function setWait(db: DatabaseSync, waitMs: number): void {
  db.exec(`pragma busy_timeout = ${Math.min(BUSY_TIMEOUT_MS, Math.max(0, Math.floor(waitMs)))};`);
}

function addColumns(db: DatabaseSync, table: keyof typeof ADDED_COLUMNS, execute: (statement: string) => void): void {
  const present = () => new Set(db.prepare("select name from pragma_table_info(?)").all(table).map((column) => column.name));
  for (const [name, definition] of Object.entries(ADDED_COLUMNS[table])) {
    if (present().has(name)) continue;
    try {
      execute(`alter table ${table} add column ${name} ${definition}`);
    } catch (error) {
      // The other container may have added it since it was looked for.
      if (!present().has(name)) throw error;
    }
  }
}

// A login's row is found and read under its step's labels only: no step takes another's row.
const loginInfo = (step: LoginStep) => `saasbtp-web login ${step} v1`;

function idHash(id: string, prefix = ""): Buffer {
  return createHash("sha256").update(prefix + id, "utf8").digest();
}

function dataKey(id: string, info: string): Buffer {
  return Buffer.from(hkdfSync("sha256", Buffer.from(id, "base64url"), Buffer.alloc(0), info, 32));
}

function seal(id: string, hash: Buffer, data: object, info = KEY_INFO): { nonce: Buffer; sealed: Buffer } {
  const nonce = randomBytes(NONCE_BYTES);
  const cipher = createCipheriv("aes-256-gcm", dataKey(id, info), nonce);
  cipher.setAAD(hash);
  const sealed = Buffer.concat([cipher.update(JSON.stringify(data), "utf8"), cipher.final(), cipher.getAuthTag()]);
  return { nonce, sealed };
}

function open(id: string, hash: Buffer, nonce: Uint8Array, sealed: Uint8Array, info = KEY_INFO): unknown {
  try {
    const bytes = Buffer.from(sealed);
    const decipher = createDecipheriv("aes-256-gcm", dataKey(id, info), Buffer.from(nonce));
    decipher.setAAD(hash);
    decipher.setAuthTag(bytes.subarray(bytes.length - TAG_BYTES));
    const plain = Buffer.concat([decipher.update(bytes.subarray(0, bytes.length - TAG_BYTES)), decipher.final()]);
    return JSON.parse(plain.toString("utf8"));
  } catch {
    return undefined;
  }
}

/**
 * The counter of the sign-ins an address starts, one of 65,536 (ADR-ARCH-086 decision 2): the first 16
 * bits of a keyed digest of the normalised address, so that the store holds no address and nobody without
 * the key can choose one that shares another's counter. The key is derived from the BFF's private key: the
 * containers of a rolling update, which hold the same one, count together.
 */
export function signInBucket(address: string, privateKey: KeyObject): number {
  const { d } = privateKey.export({ format: "jwk" });
  const key = Buffer.from(hkdfSync("sha256", Buffer.from(d!, "base64url"), Buffer.alloc(0), STARTS_KEY_INFO, 32));
  return createHmac("sha256", key).update(address, "utf8").digest().readUInt16BE(0);
}

type Row = { created_at: number; expires_at: number; nonce: Uint8Array; data: Uint8Array };

/** `waitMs`: how long opening may still wait for the other container's lock, asked before each statement. */
export function openSessionStore(path: string, options: { now?: () => number; waitMs?: () => number } = {}): SessionStore {
  const now = options.now ?? Date.now;
  const db = new DatabaseSync(path, { timeout: BUSY_TIMEOUT_MS });
  const { waitMs: left = () => BUSY_TIMEOUT_MS } = options;
  const execute = (statement: string) => {
    setWait(db, left());
    db.exec(statement);
  };
  try {
    // WAL lets the other container read while this one writes; both are on one host (ADR-ARCH-064).
    execute("pragma journal_mode = wal");
    SCHEMA.forEach(execute);
    addColumns(db, "sessions", execute);
    addColumns(db, "logins", execute);
    execute(ADDED_INDEX);
    setWait(db, BUSY_TIMEOUT_MS);
  } catch (error) {
    db.close();
    throw error;
  }

  const insert = db.prepare("insert into sessions (id_hash, created_at, expires_at, nonce, data) values (?, ?, ?, ?, ?)");
  const select = db.prepare("select created_at, expires_at, nonce, data from sessions where id_hash = ?");
  const replace = db.prepare("update sessions set nonce = ?, data = ? where id_hash = ? and expires_at > ?");
  const remove = db.prepare("delete from sessions where id_hash = ?");
  const sweep = db.prepare("delete from sessions where expires_at <= ?");
  const lease = db.prepare("update sessions set lease_until = ?, lease_holder = ? where id_hash = ? and expires_at > ? and lease_until <= ?");
  const held = db.prepare("select 1 from sessions where id_hash = ? and lease_holder = ? and lease_until > ?");
  const completeHeld = db.prepare(
    "update sessions set nonce = ?, data = ?, lease_until = 0, lease_holder = '' where id_hash = ? and lease_holder = ? and expires_at > ?",
  );
  const removeHeld = db.prepare("delete from sessions where id_hash = ? and lease_holder = ?");
  const release = db.prepare("update sessions set lease_until = 0, lease_holder = '' where id_hash = ? and lease_holder = ?");
  const insertLogin = db.prepare("insert into logins (id_hash, expires_at, nonce, data, is_transaction) values (?, ?, ?, ?, ?)");
  const takeLogin = db.prepare("delete from logins where id_hash = ? returning expires_at, nonce, data");
  const selectLogin = db.prepare("select expires_at, nonce, data from logins where id_hash = ?");
  const sweepLogins = db.prepare(
    `delete from logins where rowid in (select rowid from logins where expires_at <= ? order by expires_at limit ${SWEEP_ROWS})`,
  );
  // Leaves room for the one about to be kept.
  const trimTransactions = db.prepare(
    `delete from logins where rowid in (select rowid from logins where is_transaction = 1 order by expires_at desc limit -1 offset ${MAX_TRANSACTIONS - 1})`,
  );
  const selectStart = db.prepare("select clear_at from sign_in_starts where bucket = ?");
  const countStart = db.prepare("insert into sign_in_starts (bucket, clear_at) values (?, ?) on conflict (bucket) do update set clear_at = excluded.clear_at");
  const readable = db.prepare("select data from sessions limit 1");
  const writable = db.prepare("delete from sessions where false");

  function waiting<T>(waitMs: number, run: () => T): T {
    if (waitMs >= BUSY_TIMEOUT_MS) return run();
    setWait(db, waitMs);
    try {
      return run();
    } finally {
      setWait(db, BUSY_TIMEOUT_MS);
    }
  }

  function login(statement: StatementSync, step: LoginStep, id: string): unknown {
    if (!ID_PATTERN.test(id)) return undefined;
    const hash = idHash(id, loginInfo(step));
    const row = statement.get(hash) as Omit<Row, "created_at"> | undefined;
    if (!row || row.expires_at <= now()) return undefined;
    return open(id, hash, row.nonce, row.data, loginInfo(step));
  }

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

    read(id, waitMs = BUSY_TIMEOUT_MS) {
      if (!ID_PATTERN.test(id)) return undefined;
      const hash = idHash(id);
      const row = waiting(waitMs, () => {
        const found = select.get(hash) as Row | undefined;
        if (!found || found.expires_at > now()) return found;
        remove.run(hash);
        return undefined;
      });
      if (!row) return undefined;
      const data = open(id, hash, row.nonce, row.data) as SessionData | undefined;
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

    acquireLease(id, holder, lifetimeMs, waitMs = BUSY_TIMEOUT_MS) {
      if (!ID_PATTERN.test(id)) return false;
      const at = now();
      return waiting(waitMs, () => Number(lease.run(at + lifetimeMs, holder, idHash(id), at, at).changes) > 0);
    },

    holdsLease(id, holder, waitMs = BUSY_TIMEOUT_MS) {
      return waiting(waitMs, () => held.get(idHash(id), holder, now()) !== undefined);
    },

    completeRefresh(id, holder, data) {
      const hash = idHash(id);
      const { nonce, sealed } = seal(id, hash, data);
      return Number(completeHeld.run(nonce, sealed, hash, holder, now()).changes) > 0;
    },

    completeLiveRefresh(id, holder, data, waitMs = BUSY_TIMEOUT_MS) {
      const hash = idHash(id);
      const { nonce, sealed } = seal(id, hash, data);
      waiting(waitMs, () => db.exec("begin immediate"));
      try {
        // Read once the lock is held, since waiting for it can outlast the lease, and once only: the lease is
        // checked and the tokens written at one same time.
        const at = now();
        const written = held.get(hash, holder, at) !== undefined && Number(completeHeld.run(nonce, sealed, hash, holder, at).changes) > 0;
        db.exec("commit");
        return written;
      } catch (error) {
        if (db.isTransaction) db.exec("rollback");
        throw error;
      }
    },

    deleteHeld(id, holder, waitMs = BUSY_TIMEOUT_MS) {
      return waiting(waitMs, () => Number(removeHeld.run(idHash(id), holder).changes) > 0);
    },

    releaseLease(id, holder, waitMs = BUSY_TIMEOUT_MS) {
      return waiting(waitMs, () => Number(release.run(idHash(id), holder).changes) > 0);
    },

    startLogin(data, lifetimeMs, bucket) {
      // Encrypted before the lock is taken: the transaction holds it for its statements only.
      const id = randomBytes(ID_BYTES).toString("base64url");
      const hash = idHash(id, loginInfo("transaction"));
      const { nonce, sealed } = seal(id, hash, data, loginInfo("transaction"));
      db.exec("begin immediate");
      try {
        const at = now();
        const limit = at + START_WINDOW_MS;
        const stored = (selectStart.get(bucket) as { clear_at: number } | undefined)?.clear_at ?? 0;
        const clearAt = Math.max(Math.min(stored, limit), at) + START_COST_MS;
        if (clearAt > limit) {
          // Past the limit only when the clock was set back: brought to it, or the address would stay refused
          // until the clock catches up. Nothing else is ever written by a refusal.
          if (stored > limit) countStart.run(bucket, limit);
          db.exec(stored > limit ? "commit" : "rollback");
          return { retryAfterMs: clearAt - limit };
        }
        countStart.run(bucket, clearAt);
        sweepLogins.run(at);
        trimTransactions.run();
        insertLogin.run(hash, at + lifetimeMs, nonce, sealed, 1);
        db.exec("commit");
        return { id };
      } catch (error) {
        if (db.isTransaction) db.exec("rollback");
        throw error;
      }
    },

    createLogin(step, data, lifetimeMs, id = randomBytes(ID_BYTES).toString("base64url")) {
      const at = now();
      sweepLogins.run(at);
      const hash = idHash(id, loginInfo(step));
      const { nonce, sealed } = seal(id, hash, data, loginInfo(step));
      insertLogin.run(hash, at + lifetimeMs, nonce, sealed, 0);
      return id;
    },

    takeLogin: (step, id) => login(takeLogin, step, id),
    readLogin: (step, id) => login(selectLogin, step, id),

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
