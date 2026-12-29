import { expect, it } from "vitest";

import { uuidV7 } from "../../src/server/bff/uuid-v7";

it("makes a UUIDv7 of RFC 9562: the time, the version, the variant, and random bits", () => {
  // The time of the RFC's own example (appendix A.6).
  const made = Array.from({ length: 200 }, () => uuidV7(0x017f22e279b0));
  for (const id of made) expect(id).toMatch(/^017f22e2-79b0-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
  expect(new Set(made).size).toBe(made.length);
});
