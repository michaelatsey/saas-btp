"use client";

import { useRouter } from "next/navigation";
import { type ReactNode, useEffect, useState, useTransition } from "react";

/**
 * The session is over for the read of this page's company. The page is asked for once more, `waiting` meanwhile: the layout
 * then says it, with the way to sign in. When its own reads still succeed, `children`, which lets the person try again.
 */
export function EndedCompany({ waiting, children }: { waiting: ReactNode; children: ReactNode }) {
  const router = useRouter();
  const [asked, setAsked] = useState(false);
  const [, startTransition] = useTransition();
  useEffect(
    () =>
      // Shown with what the new read brought, never before it.
      startTransition(() => {
        router.refresh();
        setAsked(true);
      }),
    [router],
  );
  return asked ? children : waiting;
}
