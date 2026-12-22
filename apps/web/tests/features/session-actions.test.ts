import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { expect, it, vi } from "vitest";

import { SessionActions } from "../../src/features/access-platform/session-actions";

vi.mock("next/navigation", () => ({ useRouter: () => ({ refresh: () => {} }) }));

const LABELS = ["Se déconnecter", "Déconnecter mes autres appareils"];

// What each state offers (BP-002 TSK-10). `unavailable` cannot be reached in the screen tests, where the
// store cannot be made to fail.
it.each([
  ["signed-in", ["Se déconnecter", "Déconnecter mes autres appareils"]],
  // The browser still names a session, which the next person on a shared computer could find.
  ["unavailable", ["Se déconnecter"]],
  ["signed-out", []],
  ["ended", []],
])("a person %s is offered %j", (state, labels) => {
  const html = renderToStaticMarkup(createElement(SessionActions, { state }));
  expect(LABELS.filter((label) => html.includes(label))).toEqual(labels);
});
