import type { Href } from "expo-router";

// Checked by the compiler: `typecheck` fails here, on an unused directive, when the routes' types are
// not generated or not read (ADR-ARCH-069 decision 1).
it("types the routes of src/app", () => {
  const known: Href = "/";
  // @ts-expect-error No such route.
  const unknown: Href = "/nowhere";
  expect([known, unknown]).toEqual(["/", "/nowhere"]);
});
