import { chmodSync, mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { DatabaseSync } from "node:sqlite";

import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { readiness } from "../../src/server/health";
import { closeSessionStore } from "../../src/server/session";

// What the image's health check asks for (ADR-ARCH-068): ready when the session store opens, can be
// read and is not read-only. In the built server a missing setting is a 500 before this runs
// (src/instrumentation.ts); the function still refuses it.
let dir: string;
let log: ReturnType<typeof vi.spyOn>;

beforeEach(() => {
  dir = mkdtempSync(join(tmpdir(), "web-health-"));
  vi.stubEnv("API_BASE_URL", "http://127.0.0.1:1");
  vi.stubEnv("IDENTITY_BASE_URL", "http://127.0.0.1:1");
  vi.stubEnv("SESSION_DATABASE_PATH", join(dir, "data", "sessions.db"));
  log = vi.spyOn(console, "error").mockImplementation(() => {});
});

afterEach(() => {
  closeSessionStore();
  vi.unstubAllEnvs();
  vi.restoreAllMocks();
  rmSync(dir, { recursive: true, force: true });
});

describe("the server's readiness", () => {
  it("is 200 with a usable store, without calling the API or the identity host", async () => {
    const fetched = vi.spyOn(globalThis, "fetch");
    const response = readiness();
    expect(response.status).toBe(200);
    expect(response.headers.get("cache-control")).toBe("no-store");
    expect(await response.text()).toBe("");
    expect(fetched).not.toHaveBeenCalled();
    expect(log).not.toHaveBeenCalled();
  });

  it("is 503 when the store's directory cannot be created, the cause in the log only", async () => {
    writeFileSync(join(dir, "data"), "a file where the directory should be");
    const response = readiness();
    expect(response.status).toBe(503);
    expect(await response.text()).toBe("");
    expect(log).toHaveBeenCalledOnce();
  });

  it("is 503 when the file is not a database, and 200 again once it is usable", () => {
    mkdirSync(join(dir, "data"));
    writeFileSync(join(dir, "data", "sessions.db"), "not a SQLite database".repeat(100));
    expect(readiness().status).toBe(503);
    rmSync(join(dir, "data"), { recursive: true });
    expect(readiness().status).toBe(200);
  });

  // Root may write to any file.
  it.skipIf(process.getuid?.() === 0)("is 503 when the file can be read but not written", () => {
    expect(readiness().status).toBe(200);
    closeSessionStore();
    chmodSync(join(dir, "data", "sessions.db"), 0o444);
    expect(readiness().status).toBe(503);
    expect(log).toHaveBeenCalledWith(expect.stringMatching(/readonly/));
  });

  it("is 200 at once while the other container writes", () => {
    expect(readiness().status).toBe(200);
    const other = new DatabaseSync(join(dir, "data", "sessions.db"));
    other.exec("begin immediate");
    try {
      const start = performance.now();
      expect(readiness().status).toBe(200);
      expect(performance.now() - start).toBeLessThan(500);
    } finally {
      other.close();
    }
  });

  it("is 503 when a setting is missing", () => {
    vi.stubEnv("IDENTITY_BASE_URL", undefined);
    expect(readiness().status).toBe(503);
  });
});
