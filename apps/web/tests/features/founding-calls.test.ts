import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { askOpening, FOUNDING_LIMIT_MS, OPENING_LIMIT_MS, sendFounding } from "../../src/features/found-company/founding-calls";

// What a founding page understands of each answer of the web application's server (BP-001 contract.md §6).
const AUTHOR = "a".repeat(43);
const REFERENCE = "01890a5d-ac96-774b-bcce-b302099a8057";
const COMPANY = { id: REFERENCE, name: "Kouassi BTP", status: "declared" };
const REQUEST = { author: AUTHOR, organizationId: REFERENCE, organizationName: "Kouassi BTP ", workspaceName: "Siège Abidjan" };

type Call = { path: string; init: RequestInit };
let calls: Call[];
type Answer = Response | "refused" | "silent";

/** Answers by path; `silent` answers only by the end of the wait. */
function answering(answers: Record<string, Answer>) {
  vi.stubGlobal("fetch", (path: string, init: RequestInit = {}) => {
    calls.push({ path, init });
    const answer = answers[path];
    if (answer === "refused") return Promise.reject(new TypeError("fetch failed"));
    if (answer === "silent") return new Promise((_, reject) => init.signal!.addEventListener("abort", () => reject(init.signal!.reason)));
    return Promise.resolve(answer);
  });
}
const author = () => Response.json({ author: AUTHOR });
const status = (code: number) => new Response(null, { status: code });
const never = () => new AbortController().signal;

beforeEach(() => void (calls = []));
afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

describe("the opening", () => {
  it("asks who is signed in, then the reference, with nothing shown yet", async () => {
    answering({ "/bff/founding/author": author(), "/bff/founding/opening": Response.json({ reference: REFERENCE, author: AUTHOR }) });
    expect(await askOpening(never())).toEqual({ kind: "form", reference: REFERENCE, author: AUTHOR });
    expect(calls.map(({ path }) => path)).toEqual(["/bff/founding/author", "/bff/founding/opening"]);
    expect(calls[1].init).toMatchObject({ method: "POST", headers: { "X-CSRF": "1", "Content-Type": "application/json" }, body: JSON.stringify({ author: AUTHOR, shown: [] }) });
  });

  it("gives the companies the person was not shown", async () => {
    answering({ "/bff/founding/author": author(), "/bff/founding/opening": Response.json({ organizations: [COMPANY] }) });
    expect(await askOpening(never())).toEqual({ kind: "companies", companies: [{ id: REFERENCE, name: "Kouassi BTP" }] });
  });

  it.each(["/bff/founding/author", "/bff/founding/opening"])("a 401 of %s: the session is over", async (path) => {
    answering({ "/bff/founding/author": author(), "/bff/founding/opening": status(502), [path]: status(401) });
    expect(await askOpening(never())).toEqual({ kind: "ended" });
  });

  it.each<[string, Answer]>([
    ["500", status(500)],
    ["503", status(503)],
    ["another author", status(412)],
    ["no connection", "refused"],
    ["not JSON", new Response("<h1>Bad gateway</h1>")],
    ["an empty object", Response.json({})],
    ["null", Response.json(null)],
    ["no company", Response.json({ organizations: [] })],
    ["a company without a name", Response.json({ organizations: [{ id: REFERENCE }] })],
    ["a reference that is not text", Response.json({ reference: 1, author: AUTHOR })],
    ["a reference for another author", Response.json({ reference: REFERENCE, author: "b".repeat(43) })],
  ])("fails on %s", async (_, answer) => {
    answering({ "/bff/founding/author": author(), "/bff/founding/opening": answer });
    expect(await askOpening(never())).toEqual({ kind: "failed" });
  });

  it.each(["/bff/founding/author", "/bff/founding/opening"])("gives %s up when it never answers", async (path) => {
    vi.useFakeTimers();
    answering({ "/bff/founding/author": author(), "/bff/founding/opening": status(503), [path]: "silent" });
    const settled = vi.fn();
    const opening = askOpening(never()).then(settled);
    await vi.advanceTimersByTimeAsync(OPENING_LIMIT_MS - 1);
    expect(settled).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(1);
    await opening;
    expect(settled).toHaveBeenCalledWith({ kind: "failed" });
  });
});

describe("the founding", () => {
  const refusal = (errors: object) => Response.json({ type: "about:blank", title: "One or more validation errors occurred.", status: 422, errors }, { status: 422 });

  it.each([200, 201])("a %d gives the company's name", async (code) => {
    answering({ "/bff/founding": Response.json(COMPANY, { status: code }) });
    expect(await sendFounding(REQUEST, never())).toEqual({ kind: "founded", name: "Kouassi BTP" });
    expect(calls).toHaveLength(1);
    expect(calls[0].init).toMatchObject({ method: "POST", headers: { "X-CSRF": "1" }, body: JSON.stringify(REQUEST) });
  });

  it("a 422 names the fields at fault, whatever their order", async () => {
    answering({ "/bff/founding": refusal({ workspaceName: ["One message."], organizationName: ["One message."] }) });
    expect(await sendFounding(REQUEST, never())).toEqual({ kind: "refused", fields: ["organizationName", "workspaceName"] });
  });

  it.each<[string, Answer]>([
    ["a 422 on the reference", refusal({ organizationId: ["The reference must be a UUIDv7."] })],
    ["a 422 on a name and on the reference", refusal({ organizationName: ["x"], organizationId: ["x"] })],
    ["a 422 on nothing", refusal({})],
    ["a 422 without a body", status(422)],
    ["400", status(400)],
    ["401", status(401)],
    ["403", status(403)],
    ["409", status(409)],
    ["412", status(412)],
    ["502", status(502)],
    ["503", status(503)],
    ["another company than the one asked", Response.json({ ...COMPANY, id: "01890a5d-ac96-774b-bcce-b302099a8058" }, { status: 201 })],
    ["a 201 without a name", Response.json({ id: REFERENCE }, { status: 201 })],
    ["no connection", "refused"],
  ])("%s confirms nothing", async (_, answer) => {
    answering({ "/bff/founding": answer });
    expect(await sendFounding(REQUEST, never())).toEqual({ kind: "unconfirmed" });
  });

  it("waits 35 s for an answer, longer than the server's 31 s", async () => {
    vi.useFakeTimers();
    answering({ "/bff/founding": "silent" });
    expect(FOUNDING_LIMIT_MS).toBe(35_000);
    const settled = vi.fn();
    const sent = sendFounding(REQUEST, never()).then(settled);
    await vi.advanceTimersByTimeAsync(34_999);
    expect(settled).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(1);
    await sent;
    expect(settled).toHaveBeenCalledWith({ kind: "unconfirmed" });
  });
});
