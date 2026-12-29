"use client";

import { usePathname } from "next/navigation";
import { type ReactNode, useMemo } from "react";

import { ShownMenuContext } from "@/components/shown-menu";

import { ExampleTrail } from "./example-trail";
import { menuOf, placeAt, titleOf } from "./places";

/** Where the person is in the example, by the address: every part of the layout asks it. */
export function usePlace() {
  const path = usePathname();
  return useMemo(() => placeAt(path), [path]);
}

/** Gives the product's layout, below it, the menu and the header of the example. */
export function ExampleLayout({ children }: { children: ReactNode }) {
  const place = usePlace();
  const shown = useMemo(() => ({ ...menuOf(place), title: titleOf(place), trail: <ExampleTrail place={place} /> }), [place]);
  return <ShownMenuContext value={shown}>{children}</ShownMenuContext>;
}
