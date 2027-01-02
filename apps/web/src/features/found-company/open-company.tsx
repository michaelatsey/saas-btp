import { ChevronRight } from "lucide-react";
import Link from "next/link";

import { ShownText } from "@/components/shown-text";
import { buttonVariants } from "@/components/ui/button";
import { addressOf, COMPANY } from "@/lib/company-address";
import { apartOf, type CompanyLabel } from "@/lib/company-label";
import { cn } from "@/lib/utils";

type Parts = {
  companyId: string;
  label: CompanyLabel;
  /** The page's primary action. */
  main?: boolean;
  prefetch?: false;
  onFocus?: () => void;
};

/** The way into one company, at its own address. A long name goes to the next line, and what tells it from another one is under it. */
export function OpenCompany({ companyId, label, main = false, prefetch, onFocus }: Parts) {
  const apart = apartOf(label);
  return (
    <Link
      href={addressOf(COMPANY, companyId)}
      prefetch={prefetch}
      onFocus={onFocus}
      data-slot="button"
      className={cn(buttonVariants({ variant: main ? "default" : "outline", size: "lg" }), "h-auto min-h-9 w-full justify-between py-2 text-left whitespace-normal")}
    >
      <span className="min-w-0 wrap-anywhere">
        Ouvrir <ShownText>{label.name}</ShownText>
        {apart && (
          <span className="block text-sm font-normal">
            {/* The space is read, not drawn. */} <ShownText>{apart}</ShownText>
          </span>
        )}
      </span>
      <ChevronRight aria-hidden="true" data-icon="inline-end" />
    </Link>
  );
}
