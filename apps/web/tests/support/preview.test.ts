import { execFile, type ChildProcess, spawn } from "node:child_process";
import { mkdtempSync, readFileSync, rmSync } from "node:fs";
import { createServer, get, type IncomingMessage, type RequestListener, type Server } from "node:http";
import { createRequire } from "node:module";
import { type AddressInfo, connect, createServer as createTcpServer } from "node:net";
import { tmpdir } from "node:os";
import { join } from "node:path";
import type { Duplex } from "node:stream";
import { setTimeout as wait } from "node:timers/promises";
import { fileURLToPath, pathToFileURL } from "node:url";

import { afterEach, describe, expect, it, vi } from "vitest";

import { localHosts, newClientKey, PREVIEW_PORTS, SCREEN_TEST_PORTS } from "../../scripts/local-hosts.mjs";
import { answers, chosenPerson, environment, frontDoor, portTaken, takenPort } from "../../scripts/preview.mjs";
import { accountOf } from "./fake-identity-host.mjs";

// The command that opens the application on a computer, `pnpm --filter @saas-btp/web run preview`. Every port here is one
// that the system gives, so that these tests run beside it.
const WEB = fileURLToPath(new URL("../..", import.meta.url));
const PREVIEW = pathToFileURL(join(WEB, "scripts/preview.mjs")).href;
const HIDE = pathToFileURL(join(WEB, "scripts/hide-env-files.mjs")).href;

const ends: (() => unknown)[] = [];
afterEach(async () => {
  for (const end of ends.splice(0).reverse()) await end();
});

async function listen<T extends Server | ReturnType<typeof createTcpServer>>(server: T): Promise<number> {
  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  ends.push(() => {
    if ("closeAllConnections" in server) server.closeAllConnections();
    server.close();
  });
  return (server.address() as AddressInfo).port;
}

async function freePort(): Promise<number> {
  const server = createTcpServer();
  await new Promise<void>((resolve) => server.listen(0, "127.0.0.1", resolve));
  const { port } = server.address() as AddressInfo;
  await new Promise((resolve) => server.close(resolve));
  return port;
}

async function until(holds: () => Promise<boolean> | boolean, what: string) {
  for (const end = Date.now() + 4000; !(await holds()); await wait(20)) if (Date.now() > end) throw new Error(`Not seen in time: ${what}`);
}

/** The proxy in front of an application that answers with `listener`. */
async function behindFrontDoor(listener: RequestListener): Promise<{ application: Server; port: number }> {
  const application = createServer(listener);
  return { application, port: await listen(frontDoor(await listen(application))) };
}

function ask(port: number, headers: Record<string, string> = {}): Promise<{ status: number; body: string }> {
  return new Promise((resolve, reject) => {
    get({ host: "127.0.0.1", port, headers, agent: false }, async (answer: IncomingMessage) => {
      let body = "";
      for await (const chunk of answer) body += chunk;
      resolve({ status: answer.statusCode!, body });
    }).on("error", reject);
  });
}

describe("the persons", () => {
  async function stub(): Promise<string> {
    const ports = { web: await freePort(), stub: await freePort() };
    const hosts = localHosts({ ports, privateKey: newClientKey(), sessions: "/nowhere" });
    const child = spawn(process.execPath, [join(WEB, "e2e/stub-api.mjs")], { env: { ...process.env, ...hosts.stubEnv }, stdio: "ignore" });
    ends.push(() => child.kill("SIGKILL"));
    await until(() => ask(ports.stub, {}).then(() => true, () => false), "the stub");
    return hosts.stub;
  }

  it("are those of the stub, all of them, and it signs in the one chosen", async () => {
    const origin = await stub();
    const signsIn = async () => ((await (await fetch(`${origin}/__stub/people`)).json()) as { person: string }).person;
    const refused: Error = await chosenPerson(origin, "nobody").then(() => Promise.reject(new Error("accepted")), (error) => error);
    const listed = refused.message.split(": ").at(-1)!.replace(/\.$/, "").split(", ");
    const { accounts } = (await (await fetch(`${origin}/__stub/secrets`)).json()) as { accounts: string[] };
    expect(listed.length).toBeGreaterThan(1);
    expect(listed.map(accountOf)).toEqual(accounts);
    for (const person of listed) {
      expect(await chosenPerson(origin, person)).toBe(person);
      expect(await signsIn()).toBe(person);
    }
    expect(await chosenPerson(origin, undefined)).toBe("three");
    expect(await signsIn()).toBe("three");
    await expect(chosenPerson(origin, "toString")).rejects.toThrow("toString");
  });
});

describe("the ports", () => {
  it("are never those of the screen tests, the field application's included", () => {
    const field = /const PORT = (\d+);/.exec(readFileSync(join(WEB, "../mobile/playwright.config.ts"), "utf8"));
    const own = Object.values(PREVIEW_PORTS);
    expect(new Set(own).size).toBe(3);
    for (const port of [...Object.values(SCREEN_TEST_PORTS), Number(field![1])]) expect(own).not.toContain(port);
  });

  it("one that is taken is found and said in one sentence, a free one is not", async () => {
    const port = await listen(createTcpServer());
    expect(await takenPort([await freePort(), port])).toBe(port);
    expect(portTaken(port)).toMatch(new RegExp(`^Port ${port} [^.]+\\.$`));
    expect(await takenPort([await freePort()])).toBeUndefined();
  });
});

describe("what stands for the reverse proxy", () => {
  it("gives the visitor's address in place of what they wrote, and keeps the host", async () => {
    const { port } = await behindFrontDoor((req, res) => res.end(JSON.stringify([req.rawHeaders.filter((_, i, all) => all[i - 1]?.toLowerCase() === "x-forwarded-for"), req.headers.host])));
    const { body } = await ask(port, { "X-Forwarded-For": "6.6.6.6" });
    expect(JSON.parse(body)).toEqual([["127.0.0.1"], `127.0.0.1:${port}`]);
  });

  it("passes an answer on as it comes, without waiting for its end", async () => {
    let finish = () => {};
    const { port } = await behindFrontDoor((_, res) => {
      res.write("first");
      finish = () => res.end("last");
    });
    const answer = await new Promise<IncomingMessage>((resolve, reject) => get({ host: "127.0.0.1", port, agent: false }, resolve).on("error", reject));
    const parts: string[] = [];
    answer.on("data", (chunk) => parts.push(String(chunk)));
    await until(() => parts.length > 0, "the first part");
    expect(parts).toEqual(["first"]);
    finish();
    await until(() => parts.join("") === "firstlast", "the last part");
  });

  /** A WebSocket's opening through the proxy, whose application echoes what it receives. */
  async function upgraded() {
    const { application, port } = await behindFrontDoor((_, res) => void res.end("still there"));
    let inner: Duplex | undefined;
    application.on("upgrade", (_, socket) => {
      inner = socket;
      socket.on("error", () => {});
      socket.write("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n\r\n");
      socket.pipe(socket);
    });
    const visitor = connect(port, "127.0.0.1");
    visitor.on("error", () => {});
    let received = "";
    visitor.on("data", (chunk) => (received += chunk));
    visitor.write("GET /_next/hmr HTTP/1.1\r\nHost: 127.0.0.1\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n\r\n");
    await until(() => received.includes("\r\n\r\n"), "the opening");
    return { port, visitor, inner: inner!, received: () => received };
  }

  it("passes a WebSocket on, both ways", async () => {
    const { visitor, received } = await upgraded();
    expect(received()).toMatch(/^HTTP\/1\.1 101 /);
    visitor.write("hello");
    await until(() => received().endsWith("hello"), "the echo");
    visitor.destroy();
  });

  it.each(["the visitor", "the application"])("goes on when %s cuts a WebSocket", async (side) => {
    const { port, visitor, inner } = await upgraded();
    const [cut, other] = side === "the visitor" ? [visitor, inner] : [inner as typeof visitor, visitor];
    cut.resetAndDestroy();
    await until(() => other.destroyed, "the end of the other side");
    expect((await ask(port)).body).toBe("still there");
  });

  it.each(["the visitor", "the application"])("goes on when %s cuts an answer", async (side) => {
    let held = 0;
    const { port } = await behindFrontDoor((req, res) => {
      if (held > 0) return void res.end("still there");
      held += 1;
      res.on("close", () => (held = 2));
      res.write("first", () => side === "the application" && setTimeout(() => req.socket.resetAndDestroy(), 50));
    });
    const visitor = connect(port, "127.0.0.1", () => visitor.write("GET / HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"));
    visitor.on("error", () => {});
    visitor.once("data", () => side === "the visitor" && visitor.resetAndDestroy());
    await until(() => held === 2 && visitor.destroyed, "the end of both sides");
    expect((await ask(port)).body).toBe("still there");
  });

  it("says that the application does not answer", async () => {
    expect((await ask(await listen(frontDoor(await freePort())))).status).toBe(502);
  });
});

describe("the end of the command", () => {
  /** A process that holds a port and ignores SIGTERM, started by another, as `next dev` starts its server. */
  const inner = (port: number) => `process.on("SIGTERM", () => {}); require("node:net").createServer().listen(${port}, "127.0.0.1")`;
  const outer = (port: number) => `require("node:child_process").spawn(process.execPath, ["-e", ${JSON.stringify(inner(port))}], { stdio: "ignore" }); setInterval(() => {}, 1000)`;

  async function command(then: string): Promise<{ child: ChildProcess; port: number; directory: string; said: () => string }> {
    const port = await freePort();
    const directory = mkdtempSync(join(tmpdir(), "saas-btp-preview-test-"));
    const script = `
      import { rmSync } from "node:fs";
      import { supervise } from ${JSON.stringify(PREVIEW)};
      const command = supervise({ graceMs: 300 });
      command.atEnd(() => rmSync(${JSON.stringify(directory)}, { recursive: true }));
      command.start("the server", ["-e", ${JSON.stringify(outer(port))}], process.env);
      process.stdin.once("data", () => { ${then} });`;
    const child = spawn(process.execPath, ["--input-type=module", "-e", script], { stdio: ["pipe", "ignore", "pipe"] });
    ends.push(() => child.kill("SIGKILL"), () => rmSync(directory, { recursive: true, force: true }));
    let said = "";
    child.stderr!.on("data", (chunk) => (said += chunk));
    await until(async () => (await takenPort([port])) === port, "the port held");
    return { child, port, directory, said: () => said };
  }

  const ended = (child: ChildProcess) => new Promise<number | null>((resolve) => child.once("exit", resolve));

  it.each(["SIGINT", "SIGTERM", "SIGHUP", "SIGQUIT"] as const)("%s leaves no process, port nor directory", async (signal) => {
    const { child, port, directory } = await command("");
    const end = ended(child);
    child.kill(signal);
    expect(await end).toBe(0);
    expect(await takenPort([port])).toBeUndefined();
    expect(() => readFileSync(directory)).toThrow("ENOENT");
  });

  it("what a process that ended left behind is ended too, before the next one starts", async () => {
    const port = await freePort();
    const leaves = `require("node:child_process").spawn(process.execPath, ["-e", ${JSON.stringify(inner(port))}], { stdio: "ignore" }).unref(); setTimeout(() => process.exit(3), 600)`;
    const script = `
      import { supervise, takenPort } from ${JSON.stringify(PREVIEW)};
      const command = supervise({ graceMs: 200 });
      const code = await command.run(["-e", ${JSON.stringify(leaves)}], process.env);
      console.log(code, await takenPort([${port}]));
      process.kill(process.pid, "SIGINT");`;
    const said = await new Promise<string>((resolve, reject) => execFile(process.execPath, ["--input-type=module", "-e", script], (error, stdout) => (error ? reject(error) : resolve(stdout.trim()))));
    expect(said).toBe("3 undefined");
  });

  it("a port taken once the command has started is said in the same sentence, and ends the rest", async () => {
    const taken = await listen(createTcpServer());
    const { child, port, directory, said } = await command(`command.start("the other", ["-e", ${JSON.stringify(`require("node:net").createServer().listen(${taken}, "127.0.0.1")`)}], process.env, ${taken})`);
    const end = ended(child);
    child.stdin!.write("go");
    expect(await end).toBe(1);
    expect(said().trim()).toBe(portTaken(taken));
    expect(await takenPort([port])).toBeUndefined();
    expect(() => readFileSync(directory)).toThrow("ENOENT");
  });

  it("an application that never is ready is said, with what it last answered", async () => {
    const port = await listen(createServer((_, res) => res.writeHead(500).end()));
    await expect(answers("The application", `http://127.0.0.1:${port}/`, 300)).rejects.toThrow("The application is not ready after 0.3 s (500).");
    const silent = await listen(createServer(() => {}));
    await expect(answers("The application", `http://127.0.0.1:${silent}/`, 300)).rejects.toThrow("is not ready after 0.3 s");
  });

  it("an error that nothing caught leaves none either, and fails", async () => {
    const { child, port, said } = await command(`throw new Error("unexpected")`);
    const end = ended(child);
    child.stdin!.write("go");
    expect(await end).toBe(1);
    expect(said()).toContain("unexpected");
    expect(await takenPort([port])).toBeUndefined();
  });
});

describe("what stays out", () => {
  const packages = createRequire(createRequire(join(WEB, "package.json")).resolve("next/package.json"));

  it("no .env file is opened by Next.js's own reader", async () => {
    const directory = mkdtempSync(join(tmpdir(), "saas-btp-preview-env-"));
    ends.push(() => rmSync(directory, { recursive: true, force: true }));
    // A named pipe blocks whoever opens it.
    await new Promise((resolve, reject) => execFile("mkfifo", [join(directory, ".env.local"), join(directory, ".env")], (error) => (error ? reject(error) : resolve(undefined))));
    const reader = `require(${JSON.stringify(packages.resolve("@next/env"))}).loadEnvConfig(${JSON.stringify(directory)}, true); console.log("read")`;
    const read = (options: string[], timeout: number) =>
      new Promise<string>((resolve) => execFile(process.execPath, [...options, "-e", reader], { timeout, killSignal: "SIGKILL" }, (error, stdout) => resolve(error ? "blocked" : stdout.trim())));
    // The one that must answer has the time of a busy computer.
    expect(await Promise.all([read(["--import", HIDE], 4500), read([], 1500)])).toEqual(["read", "blocked"]);
  });

  it("the build that the screen tests serve is left alone: the command has its own, which no other use of Next.js takes", async () => {
    const config = async () => {
      vi.resetModules();
      return (await import("../../next.config")).default;
    };
    ends.push(() => vi.unstubAllEnvs());
    vi.stubEnv("WEB_PREVIEW", undefined);
    expect([(await config()).distDir, (await config()).typescript]).toEqual([undefined, undefined]);
    vi.stubEnv("WEB_PREVIEW", "1");
    const { distDir, typescript } = await config();
    expect(distDir).toBe(".next-preview");
    // Next.js adds the types of another build directory to a tsconfig.json that extends none.
    expect(JSON.parse(readFileSync(join(WEB, typescript!.tsconfigPath!), "utf8")).extends).toBe("./tsconfig.json");
    expect(readFileSync(join(WEB, ".gitignore"), "utf8")).toContain("/.next-preview/");
  });

  it("nothing of the shell sends a request through a proxy, nor changes what the application is given", () => {
    const shell = { PATH: "/bin", HTTP_PROXY: "http://p", https_proxy: "http://p", ALL_PROXY: "http://p", NO_PROXY: "x", NODE_USE_ENV_PROXY: "1", NODE_OPTIONS: "--use-env-proxy", API_BASE_URL: "https://staging" };
    expect(environment(shell, { API_BASE_URL: "http://127.0.0.1:1" })).toEqual({ PATH: "/bin", API_BASE_URL: "http://127.0.0.1:1" });
  });

  it("the image: its context has neither folder, and its manifest loses the script", () => {
    const allowed = readFileSync(join(WEB, "../../.dockerignore"), "utf8").split("\n").filter((line) => line.startsWith("!"));
    expect(allowed).toContain("!apps/web/src/");
    expect(allowed.filter((line) => /^!(\*|apps\/?(web\/?)?$|apps\/web\/(\*|scripts|e2e))/.test(line))).toEqual([]);
    const dependencies = readFileSync(join(WEB, "Dockerfile"), "utf8").split(/^FROM /m).find((stage) => stage.includes(" AS dependencies"))!;
    expect(dependencies.indexOf("scripts.preview")).toBeGreaterThan(dependencies.indexOf("COPY apps/web/package.json"));
  });
});
