import { expect, it, vi } from "vitest";

import { offered } from "../../src/features/access-platform/session-actions";

vi.mock("next/navigation", () => ({ useRouter: () => ({ refresh: () => {} }) }));

// What the account's menu offers in each state (BP-002 TSK-10). e2e/company.spec.ts shows the menu
// itself, in the `unavailable` state too.
it.each([
  ["signed-in", ["sign-out", "end-others"]],
  // The browser still names a session, which the next person on a shared computer could find.
  ["unavailable", ["sign-out"]],
  ["signed-out", []],
  ["ended", []],
  ["unknown", []],
] as const)("a person %s is offered %j", (state, actions) => {
  expect(offered(state)).toEqual(actions);
});
