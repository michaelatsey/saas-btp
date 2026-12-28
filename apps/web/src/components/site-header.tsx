import { Separator } from "@/components/ui/separator";
import { SidebarTrigger } from "@/components/ui/sidebar";

import { PageTitle } from "./page-title";

/** The site header of shadcn/ui's `dashboard-01`, with the page's title. `busy`: what the account was asked is under way. */
export function SiteHeader({ title, busy }: { title: string; busy: boolean }) {
  return (
    <div className="flex h-(--header-height) shrink-0 items-center gap-2 border-b transition-[width,height] ease-linear group-has-data-[collapsible=icon]/sidebar-wrapper:h-(--header-height)">
      <div className="flex w-full items-center gap-1 px-4 lg:gap-2 lg:px-6">
        <SidebarTrigger className="-ml-1" aria-busy={busy} />
        <Separator orientation="vertical" className="mx-2 h-4 data-vertical:self-auto" />
        <PageTitle key={title} inHeader>
          {title}
        </PageTitle>
      </div>
    </div>
  );
}
