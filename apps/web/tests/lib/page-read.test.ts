import { expect, it } from "vitest";

import { pageReadNumber } from "../../src/lib/page-read";

it.each([
  ["0", 0],
  ["12", 12],
  ["999999999", 999_999_999],
  // A document's own first read, then what no read of the application sends.
  [null, 0],
  ["", 0],
  ["-1", 0],
  ["1.5", 0],
  ["1000000000", 0],
  ["<b>1</b>", 0],
])("the header %j is the read number %i", (header, number) => {
  expect(pageReadNumber(header)).toBe(number);
});
