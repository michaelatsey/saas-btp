// Opens the web application on this computer, signed in as one of the stub's persons (apps/web/CLAUDE.md, "Run"):
//   pnpm --filter @saas-btp/web run preview [person] [--dev]
// It builds and starts the application, the stub of the API and the identity host (e2e/stub-api.mjs), and what stands for
// the reverse proxy, all on 127.0.0.1, until Ctrl+C. Never part of the application, nor of its image.
import { spawn } from "node:child_process";
import { rmSync } from "node:fs";
import { Agent, createServer, request } from "node:http";
import { createServer as createTcpServer } from "node:net";
import { dirname, join } from "node:path";
import { setTimeout as wait } from "node:timers/promises";
import { fileURLToPath } from "node:url";
import { parseArgs } from "node:util";

import { localHosts, newClientKey, newSessionsPath, PREVIEW_PORTS } from "./local-hosts.mjs";

const WEB = fileURLToPath(new URL("..", import.meta.url));
const NEXT = join(WEB, "node_modules/next/dist/bin/next");
const HIDE_ENV_FILES = new URL("./hide-env-files.mjs", import.meta.url).href;
/** Who signs in when nobody is named: a person with three companies. */
const DEFAULT_PERSON = "three";

/** What the person who runs the command reads, without a stack. */
class Refusal extends Error {}

/** @param {number} port */
export const portTaken = (port) => `Port ${port} is already taken on this computer: stop what uses it, perhaps another preview, then start again.`;

/** The first of these ports that something holds on 127.0.0.1. @param {number[]} ports @returns {Promise<number | undefined>} */
export async function takenPort(ports) {
  for (const port of ports) {
    const free = await new Promise((resolve, reject) => {
      const server = createTcpServer();
      server.once("error", (error) => (/** @type {NodeJS.ErrnoException} */ (error).code === "EADDRINUSE" ? resolve(false) : reject(error)));
      server.listen(port, "127.0.0.1", () => server.close(() => resolve(true)));
    });
    if (!free) return port;
  }
  return undefined;
}

/**
 * A process's environment: the shell's, less what would send a request through the network's proxy or load code, then `own`.
 * @param {Record<string, string | undefined>} shell
 * @param {Record<string, string>} own
 */
export function environment(shell, own) {
  const kept = Object.entries(shell).filter(([name]) => !/^((https?|all|no)_proxy|NODE_USE_ENV_PROXY|NODE_OPTIONS)$/i.test(name));
  return { ...Object.fromEntries(kept), ...own };
}

/**
 * One request of this command's own, through no proxy.
 * @param {string} url
 * @param {{ method?: string, body?: string, ms?: number }} [options] `ms`: how long it may take.
 * @returns {Promise<{ status: number, body: string }>}
 */
function ask(url, { method = "GET", body, ms = 10_000 } = {}) {
  return new Promise((resolve, reject) => {
    request(url, { method, agent: new Agent(), signal: AbortSignal.timeout(Math.max(1, ms)) }, async (answer) => {
      try {
        let text = "";
        for await (const chunk of answer) text += chunk;
        resolve({ status: answer.statusCode ?? 0, body: text });
      } catch (error) {
        reject(error);
      }
    })
      .on("error", reject)
      .end(body);
  });
}

/** How long a server may take to be ready: `next dev` compiles first. */
const READY_MS = 60_000;

/**
 * Waits until a server's address answers 200, and refuses past `ms` with what it last answered.
 * @param {string} name
 * @param {string} url
 * @param {number} [ms]
 */
export async function answers(name, url, ms = READY_MS) {
  let last = "no answer";
  for (const until = Date.now() + ms; Date.now() < until; await wait(Math.min(200, Math.max(0, until - Date.now())))) {
    try {
      const { status } = await ask(url, { ms: until - Date.now() });
      if (status === 200) return;
      last = String(status);
    } catch {
      last = "no answer";
    }
  }
  throw new Refusal(`${name} is not ready after ${ms / 1000} s (${last}).`);
}

/**
 * Makes the stub sign in the person named, and says who it is. The names are the stub's own.
 * @param {string} stub
 * @param {string | undefined} name
 */
export async function chosenPerson(stub, name) {
  const person = name ?? DEFAULT_PERSON;
  /** @type {{ people: string[] }} */
  const { people } = JSON.parse((await ask(`${stub}/__stub/people`)).body);
  if (!people.includes(person)) throw new Refusal(`Nobody is named « ${person} » here. The persons are: ${people.join(", ")}.`);
  const { status } = await ask(`${stub}/__stub/state`, { method: "POST", body: JSON.stringify({ person }) });
  if (status !== 204) throw new Error(`The stub answered ${status} to the person ${person}.`);
  return person;
}

/**
 * What stands for the reverse proxy: it gives the application the address of its own visitor, in place of what the visitor
 * wrote (ADR-ARCH-086 decision 1), and passes each answer on as it comes, a WebSocket too, which `next dev` needs.
 * @param {number} appPort
 */
export function frontDoor(appPort) {
  /** @param {import("node:http").IncomingMessage} req @param {string} connection */
  const passOn = (req, connection) =>
    request({
      host: "127.0.0.1",
      port: appPort,
      method: req.method,
      path: req.url,
      headers: { ...req.headers, connection, "x-forwarded-for": req.socket.remoteAddress ?? "" },
      agent: new Agent(),
    });
  const server = createServer((req, res) => {
    const sent = passOn(req, "close");
    sent.on("response", (answer) => {
      const headers = { ...answer.headers };
      delete headers.connection;
      delete headers["keep-alive"];
      res.writeHead(answer.statusCode ?? 502, headers);
      // What the application says first is shown first, before the rest of the answer comes.
      res.flushHeaders();
      answer.on("error", () => res.destroy());
      answer.pipe(res);
    });
    sent.on("error", () => {
      if (res.headersSent) res.destroy();
      else res.writeHead(502, { "content-type": "text/plain; charset=utf-8" }).end("The application does not answer.");
    });
    res.on("error", () => sent.destroy());
    res.on("close", () => sent.destroy());
    req.on("error", () => sent.destroy());
    req.pipe(sent);
  });
  server.on("upgrade", (req, visitor, head) => {
    const sent = passOn(req, "upgrade");
    visitor.on("error", () => sent.destroy());
    visitor.on("close", () => sent.destroy());
    sent.on("error", () => visitor.destroy());
    sent.on("response", () => {
      sent.destroy();
      visitor.destroy();
    });
    sent.on("upgrade", (answer, application, first) => {
      const lines = [];
      for (let index = 0; index < answer.rawHeaders.length; index += 2) lines.push(`${answer.rawHeaders[index]}: ${answer.rawHeaders[index + 1]}\r\n`);
      visitor.write(`HTTP/1.1 101 Switching Protocols\r\n${lines.join("")}\r\n`);
      for (const [from, to, start] of /** @type {const} */ ([[application, visitor, first], [visitor, application, head]])) {
        if (start.length > 0) to.write(start);
        from.on("error", () => to.destroy());
        from.on("close", () => to.destroy());
        from.pipe(to);
      }
    });
    sent.end();
  });
  return server;
}

/** Sends a signal to a process group; false when nothing is left of it. @param {number} group @param {NodeJS.Signals | 0} signal */
function signalGroup(group, signal) {
  try {
    return process.kill(-group, signal);
  } catch {
    return false;
  }
}

/**
 * Keeps the processes that the command starts, and ends them all, with what they started, whatever ends the command: a
 * signal, an error, or one of them that stops. Each is the leader of a group of its own, so Ctrl+C reaches this process alone.
 * @param {{ graceMs?: number }} [options] `graceMs`: how long they have to end by themselves.
 */
export function supervise({ graceMs = 5000 } = {}) {
  /** @type {Set<number>} */
  const groups = new Set();
  /** @type {(() => unknown)[]} */
  const last = [];
  /** @type {Promise<never> | undefined} */
  let stopping;

  /** @param {number} group */
  async function end(group) {
    for (const [signal, ms] of /** @type {const} */ ([["SIGTERM", graceMs], ["SIGKILL", 2000]])) {
      if (!signalGroup(group, signal)) return;
      for (const until = Date.now() + ms; Date.now() < until; await wait(25)) if (!signalGroup(group, 0)) return;
    }
    console.error(`The process group ${group} could not be ended.`);
  }

  /** @param {number} code @returns {Promise<never>} */
  const stop = (code) =>
    (stopping ??= (async () => {
      await Promise.all([...groups].map(end));
      for (const act of last) {
        try {
          await act();
        } catch (error) {
          console.error(error);
        }
      }
      process.exit(code);
    })());

  /** @param {unknown} error */
  const fail = (error) => {
    if (stopping) return stopping;
    console.error(error instanceof Refusal ? error.message : error);
    return stop(1);
  };

  for (const signal of ["SIGINT", "SIGTERM", "SIGHUP", "SIGQUIT"]) process.on(signal, () => void stop(0));
  process.on("uncaughtException", fail);
  process.on("unhandledRejection", fail);
  // The terminal that was closed.
  for (const stream of [process.stdout, process.stderr]) stream.on("error", () => {});

  /**
   * Starts a Node.js process. The promise gives its exit code once nothing is left of its group, whose number the system may
   * then give to another, and nothing once the command is ending.
   * @param {string[]} args
   * @param {Record<string, string | undefined>} env
   * @returns {Promise<number | null>}
   */
  function run(args, env) {
    if (stopping) return stopping;
    return new Promise((resolve, reject) => {
      const child = spawn(process.execPath, args, { cwd: WEB, env: /** @type {NodeJS.ProcessEnv} */ (env), detached: true, stdio: ["ignore", "inherit", "inherit"] });
      if (child.pid !== undefined) groups.add(child.pid);
      child.on("error", reject);
      child.on("exit", async (code) => {
        if (stopping) return;
        if (child.pid !== undefined) {
          await end(child.pid);
          groups.delete(child.pid);
        }
        if (!stopping) resolve(code);
      });
    });
  }

  return {
    run,
    fail,
    /** What to do once they have all ended. @param {() => unknown} act */
    atEnd: (act) => void last.push(act),
    /**
     * Starts a process that lasts as long as the command: its end is a failure, a port taken meanwhile said as such.
     * @param {string} name @param {string[]} args @param {Record<string, string | undefined>} env @param {number} [port]
     */
    start(name, args, env, port) {
      const refuseTaken = async () => {
        if (port !== undefined && (await takenPort([port])) !== undefined) throw new Refusal(portTaken(port));
      };
      // Before it starts, so that the sentence is all there is to read; after it ended, for a port taken in between.
      refuseTaken()
        .then(() => run(args, env))
        .then(async (code) => {
          await refuseTaken();
          throw new Refusal(`${name} ended by itself (exit code ${code}).`);
        })
        .catch(fail);
    },
  };
}

/** @param {string[]} argv */
function argumentsOf(argv) {
  try {
    const { values, positionals } = parseArgs({ args: argv, allowPositionals: true, options: { dev: { type: "boolean", default: false } } });
    if (positionals.length < 2) return { dev: values.dev, name: positionals.at(0) };
  } catch {
    // An option it does not know.
  }
  throw new Refusal("The command takes one person at most, and --dev: pnpm --filter @saas-btp/web run preview [person] [--dev].");
}

async function main() {
  const command = supervise();
  try {
    const { dev, name } = argumentsOf(process.argv.slice(2));
    const ports = PREVIEW_PORTS;
    const taken = await takenPort(Object.values(ports));
    if (taken !== undefined) throw new Refusal(portTaken(taken));

    const sessions = newSessionsPath("saas-btp-web-preview");
    command.atEnd(() => rmSync(dirname(sessions), { recursive: true, force: true }));
    const hosts = localHosts({ ports, privateKey: newClientKey(), sessions });

    // First, so that the address is this command's from now on.
    const door = frontDoor(ports.app);
    door.on("error", (error) => command.fail(/** @type {NodeJS.ErrnoException} */ (error).code === "EADDRINUSE" ? new Refusal(portTaken(ports.web)) : error));
    door.listen(ports.web, "127.0.0.1");

    command.start("The stub of the API and the identity host", ["e2e/stub-api.mjs"], environment(process.env, hosts.stubEnv), ports.stub);
    await answers("The stub of the API and the identity host", `${hosts.stub}/__stub/health`);
    const person = await chosenPerson(hosts.stub, name);

    const env = environment(process.env, {
      ...hosts.webEnv,
      NODE_ENV: dev ? "development" : "production",
      NEXT_TELEMETRY_DISABLED: "1",
      // A build directory of its own (next.config.ts).
      WEB_PREVIEW: "1",
      NODE_OPTIONS: `--import ${HIDE_ENV_FILES}`,
    });
    if (!dev && (await command.run([NEXT, "build"], env)) !== 0) throw new Refusal("The build failed: its output is above.");
    command.start("The application", [NEXT, dev ? "dev" : "start", "-p", String(ports.app), "-H", "127.0.0.1"], env, ports.app);
    await answers("The application", `http://127.0.0.1:${ports.app}/health/ready`);

    console.log(`\nOpen ${hosts.web} and press « Se connecter »: « ${person} » signs in.${dev ? " A change in the code is seen at once." : ""}\nCtrl+C stops everything.\n`);
  } catch (error) {
    await command.fail(error);
  }
}

if (import.meta.main) await main();
