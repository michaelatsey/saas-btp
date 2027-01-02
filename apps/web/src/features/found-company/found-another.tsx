"use client";

import { Plus } from "lucide-react";
import Link from "next/link";
import { useState } from "react";

import { useReadAgain } from "@/components/fresh-names";
import { useReturn } from "@/components/hooks/use-return";
import { buttonVariants } from "@/components/ui/button";
import { FOUNDING_PATH } from "@/lib/founding-page";
import { cn } from "@/lib/utils";

import { carryShown } from "./shown-companies";

const forget = () => carryShown(undefined);

/**
 * The link to the founding page, given the companies `shown` on the screen, which it carries there. They are forgotten when the
 * person leaves the tab or comes back to it.
 */
export function useFoundAnother() {
  useReturn(forget, forget);
  // Not `onClick`: another tab has a memory of its own, and its founding page shows the companies first.
  return (shown: string[] | undefined) => ({ href: FOUNDING_PATH, onNavigate: () => carryShown(shown) });
}

/**
 * « Créer une autre entreprise », under the companies that a page shows, `shown` by their identifiers while they are on the screen. It comes
 * with the first of them, so that the list moves nothing, then stays while the names are read again, until the page says that they cannot be
 * (ADR-ARCH-098 section 3).
 */
export function FoundAnother({ shown }: { shown: string[] | undefined }) {
  const { unreachable } = useReadAgain();
  const [offered, setOffered] = useState(false);
  if (shown && !offered) setOffered(true);
  const link = useFoundAnother();
  if (!offered || unreachable) return null;
  return (
    <Link {...link(shown)} data-slot="button" className={cn(buttonVariants({ variant: "outline", size: "lg" }), "w-full max-w-xl")}>
      <Plus aria-hidden="true" data-icon="inline-start" />
      Créer une autre entreprise
    </Link>
  );
}
