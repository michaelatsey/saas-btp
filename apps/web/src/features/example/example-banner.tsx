import { Info } from "lucide-react";
import Link from "next/link";

import { Alert, AlertDescription, AlertTitle } from "@/components/ui/alert";
import { buttonVariants } from "@/components/ui/button";
import { cn } from "@/lib/utils";

/** On every page of the example, and nothing closes it: an invented danger must never be taken for a real one. */
export function ExampleBanner() {
  return (
    // A note, and not shadcn/ui's `alert`: it is no news, and would interrupt a screen reader on every page.
    <Alert role="note" data-example-banner="">
      <Info aria-hidden="true" />
      <AlertTitle>Exemple : ces données sont inventées.</AlertTitle>
      {/* Under the sentence and in line with it: shadcn/ui's AlertAction would cover the sentence on a phone. */}
      <AlertDescription>
        <Link href="/" prefetch={false} data-slot="button" className={cn(buttonVariants({ variant: "ghost", size: "sm" }), "border-0 px-0 hover:bg-transparent")}>
          Quitter l&apos;exemple
        </Link>
      </AlertDescription>
    </Alert>
  );
}
