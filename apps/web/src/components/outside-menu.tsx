"use client";

import { createContext, type ReactNode, useContext, useLayoutEffect } from "react";

/** How the content tells the frame around it that the product's menu is not for this person. */
export const OutsideMenuContext = createContext<(outside: boolean) => void>(() => {});

/** Hides a part of the product's layout as soon as such a content is in the page, before the frame takes it away. */
export const WHILE_INSIDE_MENU = "[body:has([data-outside-menu])_&:not([data-seen-product]_*)]:hidden";

/** A content shown without the product's menu: the person has no company, or their session is over. */
export function OutsideMenu({ children }: { children: ReactNode }) {
  const tell = useContext(OutsideMenuContext);
  useLayoutEffect(() => {
    tell(true);
    return () => tell(false);
  }, [tell]);
  return (
    <div data-outside-menu="" className="contents">
      {children}
    </div>
  );
}
