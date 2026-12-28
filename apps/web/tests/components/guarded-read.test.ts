import { beforeEach, expect, it, vi } from "vitest";

import { DELAYS_MS, guardReads } from "../../src/components/guarded-read";

const ORIGIN = "https://rocelis.test";
const RSC = { rsc: "1" };

let number: number;
let path: string;
let calls: { url: string; read: string | null }[];
let answers: ((signal: AbortSignal) => Response | Promise<Response>)[];
let waits: number[];
let failures: number[];

const page = (body = "names") => new Response(body, { headers: { "content-type": "text/x-component" } });
const refused = () => Promise.reject(new TypeError("Failed to fetch"));
const gateway = (status: number) => new Response("<h1>Bad gateway</h1>", { status, headers: { "content-type": "text/html" } });
const cutShort = () =>
  new Response(new ReadableStream({ start: (c) => { c.enqueue(new Uint8Array([1])); c.error(new TypeError("cut")); } }), { headers: { "content-type": "text/x-component" } });

function guard(pause?: (ms: number, signal: AbortSignal) => Promise<void>) {
  return guardReads({
    fetch: vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      calls.push({ url: String(input), read: new Headers(init?.headers).get("x-page-read") });
      return answers.shift()!(init?.signal ?? new AbortController().signal);
    }),
    origin: ORIGIN,
    path: () => path,
    number: () => number,
    onFailures: (count) => failures.push(count),
    pause: pause ?? (async (ms) => void waits.push(ms)),
  });
}

beforeEach(() => {
  [number, path, calls, answers, waits, failures] = [3, "/constats", [], [], [], []];
});

it("a read of the page shown carries the present number, and its answer is given whole", async () => {
  answers = [() => page()];
  const answer = await guard().fetch(new URL("/constats?_rsc=1", ORIGIN), { headers: RSC });
  expect(await answer.text()).toBe("names");
  expect(calls).toEqual([{ url: `${ORIGIN}/constats?_rsc=1`, read: "3" }]);
});

it("the router never sees a read that fails: it is asked again, less and less often", async () => {
  answers = [refused, () => gateway(502), cutShort, () => gateway(200), () => page()];
  const answer = await guard().fetch(`${ORIGIN}/constats`, { headers: RSC });
  expect(await answer.text()).toBe("names");
  expect(calls).toHaveLength(5);
  expect(waits).toEqual([...DELAYS_MS, DELAYS_MS.at(-1)]);
  expect(failures).toEqual([1, 2, 3, 4, 0]);
});

it("a read whose number is over is given up and asked again at once with the new one", async () => {
  const never = (signal: AbortSignal) => new Promise<Response>((_, reject) => signal.addEventListener("abort", () => reject(signal.reason)));
  answers = [never, () => page("fresh")];
  const made = guard();
  const answer = made.fetch(`${ORIGIN}/constats`, { headers: RSC });
  expect(made.underWay()).toBe(true);
  number = 4;
  made.renew();
  expect(await (await answer).text()).toBe("fresh");
  expect(calls.map(({ read }) => read)).toEqual(["3", "4"]);
  expect([waits, made.underWay()]).toEqual([[], false]);
});

it("an answer that comes with a number that is over is not given, even whole", async () => {
  answers = [() => { number = 4; return page("former"); }, () => page("fresh")];
  expect(await (await guard().fetch(`${ORIGIN}/constats`, { headers: RSC })).text()).toBe("fresh");
});

it("a new number ends the wait between two tries", async () => {
  answers = [refused, () => page()];
  const made = guard((_, signal) => new Promise((resolve) => signal.addEventListener("abort", () => resolve())));
  const answer = made.fetch(`${ORIGIN}/constats`, { headers: RSC });
  await vi.waitFor(() => expect(failures).toEqual([1]));
  number = 4;
  made.renew();
  expect((await answer).status).toBe(200);
});

it.each([
  ["another page", "/rapports", { headers: RSC }],
  ["a link asked ahead of time", "/constats", { headers: { ...RSC, "next-router-prefetch": "1" } }],
  ["what is not a page's data", "/constats", {}],
  ["an account action", "/constats", { method: "POST", headers: RSC }],
  ["another origin", "https://elsewhere.test/constats", { headers: RSC }],
])("%s passes untouched, its failure included", async (_, to, init) => {
  answers = [() => gateway(502)];
  expect((await guard().fetch(new URL(to, ORIGIN), init)).status).toBe(502);
  expect(calls).toEqual([{ url: new URL(to, ORIGIN).href, read: null }]);
});

it("opening another page asks a read that is held again at once, and is itself left alone", async () => {
  const never = (signal: AbortSignal) => new Promise<Response>((_, reject) => signal.addEventListener("abort", () => reject(signal.reason)));
  answers = [never, () => page("again"), () => page("documents")];
  const made = guard();
  const held = made.fetch(`${ORIGIN}/constats`, { headers: RSC });
  const [read, opened] = await Promise.all([held, made.fetch(`${ORIGIN}/documents`, { headers: RSC })]);
  expect([await read.text(), await opened.text()].sort()).toEqual(["again", "documents"]);
  expect(calls.map(({ url, read: carried }) => [url, carried])).toEqual(expect.arrayContaining([[`${ORIGIN}/documents`, null]]));
  expect(calls).toHaveLength(3);
  // Given up on purpose, it is no failure of the connection.
  expect([waits, failures]).toEqual([[], [0]]);
});

it("the application's word that the page is gone is the router's to deal with, not that of anything on the way", async () => {
  const gone = () => new Response("not found", { status: 404, headers: { "content-type": "text/x-component" } });
  answers = [() => gateway(403), () => gateway(404), gone];
  const answer = await guard().fetch(`${ORIGIN}/constats`, { headers: RSC });
  expect([answer.status, await answer.text()]).toEqual([404, "not found"]);
  expect(waits).toEqual(DELAYS_MS.slice(0, 2));
});
