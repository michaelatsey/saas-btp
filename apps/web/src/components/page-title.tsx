"use client";

import { type ReactNode, useEffect, useRef } from "react";

/** Gives the page's title the focus when it appears and nothing else has it. The title needs `tabIndex={-1}`. */
export function useTitleFocus() {
  const title = useRef<HTMLHeadingElement>(null);
  useEffect(() => {
    // A link of the page just left, hidden now, may still have it: the browser takes it away a moment later.
    const focused = document.activeElement;
    if (!focused || focused === document.body || !focused.checkVisibility()) title.current?.focus({ preventScroll: true });
  }, []);
  return title;
}

/**
 * The page's one title, under a short word that says where the person is when no menu does. It takes the focus when it
 * appears and nothing else has it: a screen reader then starts there, on arriving as after an action whose
 * button is gone. `inHeader`: as the site header of shadcn/ui's `dashboard-01` draws it. `level`: `h2` for
 * what a page says under the title that its header already has.
 */
export function PageTitle({ step, inHeader = false, level: Level = "h1", children }: { step?: string; inHeader?: boolean; level?: "h1" | "h2"; children: ReactNode }) {
  const title = useTitleFocus();
  if (inHeader) {
    return (
      <h1 ref={title} tabIndex={-1} className="truncate text-base font-medium outline-none leading-[calc(var(--header-height)-1px)] md:shrink-0">
        {children}
      </h1>
    );
  }
  return (
    <div className="flex flex-col gap-2">
      {step && (
        <p data-step="" className="text-sm text-muted-foreground">
          {step}
        </p>
      )}
      <Level
        ref={title}
        tabIndex={-1}
        className="font-heading text-[1.75rem] leading-[1.2] font-semibold tracking-[-0.02em] wrap-anywhere outline-none lg:text-[2rem]"
      >
        {children}
      </Level>
    </div>
  );
}
