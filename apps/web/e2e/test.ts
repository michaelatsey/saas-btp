import { createHash } from "node:crypto";

import { test as base } from "@playwright/test";

/** The browsers' addresses, each test having one of them: one address may start 200 sign-ins at once (ADR-ARCH-086). */
export const ADDRESSES = Array.from({ length: 64 }, (_, index) => `198.51.100.${100 + index}`);

/** What the edge writes for the browser of a test: its address, the same each time the test runs. */
export const fromEdge = (testId: string) => ({ "X-Forwarded-For": ADDRESSES[createHash("sha256").update(testId).digest()[0] % ADDRESSES.length] });

export const test = base.extend({
  extraHTTPHeaders: async ({}, give, info) => give(fromEdge(info.testId)),
});
