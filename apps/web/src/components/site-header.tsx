import { CirclePlus } from "lucide-react";
import Link from "next/link";
import type { ReactNode } from "react";

import { buttonVariants } from "@/components/ui/button";
import { Separator } from "@/components/ui/separator";
import { SidebarTrigger } from "@/components/ui/sidebar";

import type { Menu } from "./menu-entries";
import { WHILE_INSIDE_MENU } from "./outside-menu";
import { PageTitle } from "./page-title";

/**
 * The site header of shadcn/ui's `dashboard-01`, with the page's title and, on the page that has one, the first thing
 * to do. `trail` takes the place of the title, and holds it. `busy`: what the account was asked is under way.
 */
export function SiteHeader({ title, trail, create, busy }: { title: string; trail?: ReactNode; create?: Menu["create"]; busy: boolean }) {
  return (
    <div
      className={`flex h-(--header-height) shrink-0 items-center gap-2 border-b transition-[width,height] ease-linear group-has-data-[collapsible=icon]/sidebar-wrapper:h-(--header-height) ${WHILE_INSIDE_MENU}`}
    >
      <div className="flex w-full items-center gap-1 px-4 lg:gap-2 lg:px-6">
        <SidebarTrigger className="-ml-1" aria-busy={busy} />
        <Separator orientation="vertical" className="mx-2 h-4 data-vertical:self-auto" />
        {trail ?? (
          <PageTitle key={title} inHeader>
            {title}
          </PageTitle>
        )}
        {create && (
          <div className="ml-auto flex items-center gap-2">
            {/* A link with the look of `Button`, as shadcn/ui asks: `Button` itself would call it a button. */}
            <Link href={create.path} prefetch={false} data-slot="button" className={buttonVariants({ size: "sm" })}>
              <CirclePlus aria-hidden="true" data-icon="inline-start" />
              {/* Under 23rem there is no room for these words and the whole title: the icon stands for them. */}
              <span className="max-[23rem]:sr-only">{create.label}</span>
            </Link>
          </div>
        )}
      </div>
    </div>
  );
}
