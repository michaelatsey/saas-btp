import { CirclePlus } from "lucide-react";
import Link from "next/link";
import type { ReactNode } from "react";

import { buttonVariants } from "@/components/ui/button";
import { Separator } from "@/components/ui/separator";
import { SidebarTrigger } from "@/components/ui/sidebar";

import { addressOf } from "@/lib/company-address";

import { ForCompany } from "./for-company";
import type { Menu } from "./menu-entries";
import { WHILE_INSIDE_MENU } from "./outside-menu";
import { PageTitle } from "./page-title";

/**
 * The site header of shadcn/ui's `dashboard-01`, with the page's title and, on the page that has one, the first thing
 * to do, for a person whose company is known. `path`: the page's, since two pages may have one title. `company`: the one of the page,
 * beside the title, or under it on a phone. `busy`: what the account was asked is under way.
 */
export function SiteHeader({ path, title, create, company, busy }: { path: string; title: string; create?: Menu["create"]; company?: ReactNode; busy: boolean }) {
  return (
    <div
      className={`flex min-h-(--header-height) shrink-0 items-start gap-2 border-b transition-[width,height] ease-linear ${WHILE_INSIDE_MENU}`}
    >
      <div className="flex w-full items-start gap-1 px-4 lg:gap-2 lg:px-6">
        <SidebarTrigger className="-ml-1 mt-2.5" aria-busy={busy} />
        <Separator orientation="vertical" className="mx-2 mt-4 h-4 data-vertical:self-auto" />
        {/* The title's line is as high as the header was. On a phone a company comes under it, in a place kept for one line of it. */}
        <div className="min-w-0 flex-1 max-md:pb-1 md:flex md:items-center md:gap-2">
          <PageTitle key={path} inHeader>
            {title}
          </PageTitle>
          {company && (
            <div className="min-w-0 text-xs text-muted-foreground max-md:-mt-3.5 max-md:min-h-4 md:order-first md:text-sm">
              {company}
            </div>
          )}
        </div>
        {create && (
          <ForCompany>
            {(companyId) => (
              <div className="mt-2.5 ml-auto flex shrink-0 items-center gap-2">
                {/* A link with the look of `Button`, as shadcn/ui asks: `Button` itself would call it a button. */}
                <Link href={addressOf(create.path, companyId)} prefetch={false} data-slot="button" className={buttonVariants({ size: "sm" })}>
                  <CirclePlus aria-hidden="true" data-icon="inline-start" />
                  {/* Under 23rem there is no room for these words and the whole title: the icon stands for them. */}
                  <span className="max-[23rem]:sr-only">{create.label}</span>
                </Link>
              </div>
            )}
          </ForCompany>
        )}
      </div>
    </div>
  );
}
