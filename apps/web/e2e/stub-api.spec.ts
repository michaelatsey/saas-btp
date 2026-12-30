import { expect, test } from "@playwright/test";

// The API stub's state endpoint accepts only what the tests need, and refuses the rest with a 400:
// `available` a boolean, `delayMs` an integer from 0 to 5000 (the longest wait a test needs is under
// readApiStatus's 3s timeout; 5000 leaves room to test that timeout), `identityAvailable` a boolean, `person` one the
// stub knows, `tokenSeconds` an integer from 1 to 600, `foundingRefused` a boolean, a body of 1 KiB at most.
const STATE = "http://127.0.0.1:4010/__stub/state";

test("the stub accepts the states the tests set", async ({ request }) => {
  for (const data of [{ available: true }, { available: false, delayMs: 0 }, { available: true, delayMs: 5000 }, { identityAvailable: false }, { person: "several", tokenSeconds: 20 }, { foundingRefused: true }, {}]) {
    expect((await request.post(STATE, { data })).status(), JSON.stringify(data)).toBe(204);
  }
  await request.post(STATE, { data: { available: true, delayMs: 0 } });
});

test("the stub refuses a state outside what the tests need", async ({ request }) => {
  const refused: Array<[string, string]> = [
    ["not JSON", "{"],
    ["a delay above the bound", JSON.stringify({ delayMs: 5001 })],
    ["a negative delay", JSON.stringify({ delayMs: -1 })],
    ["a fractional delay", JSON.stringify({ delayMs: 1.5 })],
    ["an infinite delay", '{"delayMs": 1e400}'],
    ["a delay as text", JSON.stringify({ delayMs: "100" })],
    ["availability as text", JSON.stringify({ available: "yes" })],
    ["the identity host's availability as text", JSON.stringify({ identityAvailable: "yes" })],
    ["the founding's refusal as text", JSON.stringify({ foundingRefused: "yes" })],
    ["a person it does not know", JSON.stringify({ person: "toString" })],
    ["tokens that never expire", JSON.stringify({ tokenSeconds: 601 })],
    ["a body that is not an object", JSON.stringify([1])],
    ["a body over 1 KiB", JSON.stringify({ available: true, pad: "x".repeat(1100) })],
  ];
  for (const [name, body] of refused) {
    expect((await request.post(STATE, { data: Buffer.from(body), headers: { "content-type": "application/json" } })).status(), name).toBe(400);
  }
  for (const body of ["{", JSON.stringify({ contactConfirmed: "no" }), JSON.stringify({ othersCompany: 1 }), JSON.stringify({ othersNext: 11 })]) {
    expect((await request.post("http://127.0.0.1:4010/__stub/founding", { data: Buffer.from(body), headers: { "content-type": "application/json" } })).status(), body).toBe(400);
  }
  // The stub still answers after them.
  expect((await request.get("http://127.0.0.1:4010/__stub/health")).status()).toBe(200);
});
