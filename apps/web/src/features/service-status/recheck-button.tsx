"use client";

import { RefreshCw } from "lucide-react";
import { useRouter } from "next/navigation";
import { useTransition } from "react";

import { Button } from "@/components/ui/button";

// The page's one primary action: renders the page again on the web application's server, which reads
// the API again. The browser calls the web application's server only (ADR-ARCH-059 decision 3).
export function RecheckButton() {
  const router = useRouter();
  const [pending, startTransition] = useTransition();
  return (
    <Button
      className="w-full"
      aria-busy={pending}
      onClick={() => startTransition(() => router.refresh())}
    >
      <RefreshCw aria-hidden="true" data-icon="inline-start" className={pending ? "animate-spin" : undefined} />
      Vérifier à nouveau
    </Button>
  );
}
