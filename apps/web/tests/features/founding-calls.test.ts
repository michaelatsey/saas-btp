import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { askNext, askOpening, FOUNDING_LIMIT_MS, OPENING_LIMIT_MS, sendFounding } from "../../src/features/found-company/founding-calls";

// What a founding page understands of each answer of the web application's server (BP-001 contract.md §6).
const AUTHOR = "a".repeat(43);
const REFERENCE = "01890a5d-ac96-774b-bcce-b302099a8057";
const COMPANY = { id: REFERENCE, name: "Kouadio BTP", status: "declared" };
const REQUEST = { author: AUTHOR, organizationId: REFERENCE, organizationName: "Kouadio BTP ", workspaceName: "Siège Abidjan" };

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
    expect(await askOpening(never())).toEqual({ kind: "companies", companies: [{ id: REFERENCE, name: "Kouadio BTP" }], author: AUTHOR });
  });

  it("says which companies the person was shown, to the account that was shown them alone", async () => {
    const opening = { "/bff/founding/opening": Response.json({ organizations: [COMPANY] }) };
    answering({ "/bff/founding/author": author(), ...opening });
    await askOpening(never(), { author: AUTHOR, ids: [REFERENCE] });
    answering({ "/bff/founding/author": Response.json({ author: "b".repeat(43) }), ...opening });
    await askOpening(never(), { author: AUTHOR, ids: [REFERENCE] });
    expect([calls[1], calls[3]].map(({ init }) => init.body)).toEqual([JSON.stringify({ author: AUTHOR, shown: [REFERENCE] }), JSON.stringify({ author: "b".repeat(43), shown: [] })]);
  });

  it("gives the companies that the page before showed", async () => {
    answering({ "/bff/founding/author": author(), "/bff/founding/opening": Response.json({ organizations: [COMPANY] }) });
    await askOpening(never(), { ids: [REFERENCE] });
    expect(calls[1].init.body).toBe(JSON.stringify({ author: AUTHOR, shown: [REFERENCE] }));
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

describe("the opening after a 409", () => {
  const NEXT = "01890a5d-ac96-774b-bcce-b302099a8058";

  it("asks for the reference that follows, for the request's own author", async () => {
    answering({ "/bff/founding/opening": Response.json({ reference: NEXT, author: AUTHOR }) });
    const next = { kind: "form", reference: NEXT, author: AUTHOR };
    expect(await askNext(REQUEST, { author: AUTHOR, ids: ["a"] }, never())).toEqual(next);
    expect(calls.map(({ path }) => path)).toEqual(["/bff/founding/opening"]);
    expect(calls[0].init.body).toBe(JSON.stringify({ author: AUTHOR, shown: ["a"], follows: REFERENCE }));
    // Shown by another page, or to somebody else.
    await askNext(REQUEST, { ids: ["a"] }, never());
    expect(calls[1].init.body).toBe(JSON.stringify({ author: AUTHOR, shown: ["a"], follows: REFERENCE }));
    await askNext(REQUEST, { author: "b".repeat(43), ids: ["a"] }, never());
    expect(calls[2].init.body).toBe(JSON.stringify({ author: AUTHOR, shown: [], follows: REFERENCE }));
  });

  it.each<[string, Answer, object]>([
    ["companies", Response.json({ organizations: [COMPANY] }), { kind: "companies", companies: [{ id: REFERENCE, name: "Kouadio BTP" }], author: AUTHOR }],
    ["401", status(401), { kind: "ended" }],
    ["412", status(412), { kind: "another" }],
    ["502", status(502), { kind: "failed" }],
    ["no connection", "refused", { kind: "failed" }],
  ])("tells %s", async (_, answer, told) => {
    answering({ "/bff/founding/opening": answer });
    expect(await askNext(REQUEST, undefined, never())).toEqual(told);
  });
});

describe("the founding", () => {
  const refusal = (errors: object) => Response.json({ type: "about:blank", title: "One or more validation errors occurred.", status: 422, errors }, { status: 422 });

  it.each([200, 201])("a %d gives the company's name", async (code) => {
    answering({ "/bff/founding": Response.json(COMPANY, { status: code }) });
    expect(await sendFounding(REQUEST, never())).toEqual({ kind: "founded", name: "Kouadio BTP" });
    expect(calls).toHaveLength(1);
    expect(calls[0].init).toMatchObject({ method: "POST", headers: { "X-CSRF": "1" }, body: JSON.stringify(REQUEST) });
  });

  it("a 422 names the fields at fault, whatever their order", async () => {
    answering({ "/bff/founding": refusal({ workspaceName: ["One message."], organizationName: ["One message."] }) });
    expect(await sendFounding(REQUEST, never())).toEqual({ kind: "refused", fields: ["organizationName", "workspaceName"] });
  });

  /** The status came, and the connection was lost before the body was whole. */
  const cut = (code: number) => new Response(new ReadableStream({ start: (stream) => stream.error(new TypeError("terminated")) }), { status: code });

  it.each<[string, Answer, string]>([
    ["409", status(409), "in-use"],
    ["403", status(403), "contact"],
    ["401", status(401), "ended"],
    ["412", status(412), "another"],
    ["400", status(400), "defect"],
    ["404", status(404), "defect"],
    ["413", status(413), "defect"],
    ["429", status(429), "defect"],
    ["a 422 on the reference", refusal({ organizationId: ["The reference must be a UUIDv7."] }), "defect"],
    ["a 422 on a name and on the reference", refusal({ organizationName: ["x"], organizationId: ["x"] }), "defect"],
    ["a 422 on nothing", refusal({}), "defect"],
    ["a 422 without a body", status(422), "defect"],
    ["a 422 whose body is lost", cut(422), "defect"],
    ["a 403 whose body is lost", cut(403), "contact"],
  ])("%s has its own meaning", async (_, answer, kind) => {
    answering({ "/bff/founding": answer });
    expect(await sendFounding(REQUEST, never())).toEqual({ kind });
  });

  it.each<[string, Answer]>([
    ["a 201 whose body is lost", cut(201)],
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
