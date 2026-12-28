"use client";

import { type ReactNode, useEffect, useRef } from "react";

/**
 * The page's one title, under a short word that says where the person is when no menu does. It takes the focus when it
 * appears and nothing else has it: a screen reader then starts there, on arriving as after an action whose
 * button is gone.
 */
export function PageTitle({ step, children }: { step?: string; children: ReactNode }) {
  const title = useRef<HTMLHeadingElement>(null);
  useEffect(() => {
    if (document.activeElement === document.body) title.current?.focus({ preventScroll: true });
  }, []);
  return (
    <div className="flex flex-col gap-2">
      {step && (
        <p data-step="" className="text-sm text-muted-foreground">
          {step}
        </p>
      )}
      <h1
        ref={title}
        tabIndex={-1}
        className="font-heading text-[1.75rem] leading-[1.2] font-semibold tracking-[-0.02em] wrap-anywhere outline-none lg:text-[2rem]"
      >
        {children}
      </h1>
    </div>
  );
}
