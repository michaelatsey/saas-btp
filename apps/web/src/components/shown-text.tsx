"use client";

import { useLayoutEffect, useRef } from "react";

/**
 * A text that is in the document only while its page is shown. Next.js keeps former pages hidden in the document,
 * where React puts off their updates as long as it likes: a name taken away by an update could stay there. An
 * effect is undone in the very commit that hides the page, so the text is written, and taken out, by one.
 */
export function ShownText({ children: text }: { children: string }) {
  const place = useRef<HTMLSpanElement>(null);
  useLayoutEffect(() => {
    const element = place.current!;
    element.textContent = text;
    return () => {
      element.textContent = "";
    };
  }, [text]);
  return <span ref={place} />;
}
