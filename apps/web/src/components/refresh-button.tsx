"use client";

import { RefreshCw } from "lucide-react";
import { useRouter } from "next/navigation";
import { useEffect, useRef, useTransition } from "react";

import { ActionArrow } from "@/components/action-arrow";
import { Button } from "@/components/ui/button";

/**
 * Tries again: renders the page again on the web application's server, which reads everything again. The
 * browser calls that server only (ADR-ARCH-059 decision 3). When what it brought takes its place, the focus
 * goes there: to the title of the page's content, or to the section it was in.
 */
export function RefreshButton({ variant = "default", children }: { variant?: "default" | "outline"; children: string }) {
  const router = useRouter();
  const [pending, startTransition] = useTransition();
  const part = useRef<HTMLElement>(null);

  useEffect(
    () => () => {
      // Never taken from where the person has gone meanwhile.
      if (part.current && document.activeElement === document.body) (part.current.querySelector("h1") ?? part.current).focus();
    },
    [],
  );

  function refresh(button: HTMLElement) {
    part.current = button.closest<HTMLElement>("section, main");
    startTransition(() => router.refresh());
  }

  return (
    <Button variant={variant} size="lg" className="w-full" aria-busy={pending} onClick={(event) => refresh(event.currentTarget)}>
      {variant === "outline" && (
        <RefreshCw aria-hidden="true" data-icon="inline-start" className={pending ? "animate-spin motion-reduce:animate-none" : undefined} />
      )}
      {children}
      {variant === "default" && <ActionArrow busy={pending} />}
    </Button>
  );
}
