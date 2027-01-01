"use client";

import { type ReactNode, useEffect } from "react";

import { AppSidebar, MEASURES } from "@/components/app-sidebar";
import { COMPANIES, CompanyPlace, CompanySquare } from "@/components/company-place";
import { FixedCompany } from "@/components/for-company";
import { shownMenu } from "@/components/menu-entries";
import { PageColumns } from "@/components/page-layout";
import { ShownText } from "@/components/shown-text";
import { SiteHeader } from "@/components/site-header";
import { SidebarInset, SidebarProvider } from "@/components/ui/sidebar";
import { addressOf, COMPANY } from "@/lib/company-address";
import { measureName } from "@/lib/declared-name";
import { initialsOf } from "@/lib/initials";

import { NoSite } from "./company-pages";

const HOME = "Vue d'ensemble";

/** In the place of the company that is not founded yet: no link is followed here. */
const NO_COMPANY = "00000000-0000-0000-0000-000000000000";

/**
 * The product as the founder will find it, beside the form: its own menu, header and first page, with the company's
 * name in its place as it is typed. Seen only: it takes no press and no focus, and is not read out. `account`: the
 * account's place in the menu.
 */
export function SeenProduct({ company, account }: { company: string; account: ReactNode }) {
  // shadcn/ui's shortcut for the menu would write the choice of the person's own menu, which is not on this page.
  useEffect(() => {
    const shortcut = (event: KeyboardEvent) => {
      if (event.key === "b" && (event.metaKey || event.ctrlKey)) event.stopImmediatePropagation();
    };
    window.addEventListener("keydown", shortcut, { capture: true });
    return () => window.removeEventListener("keydown", shortcut, { capture: true });
  }, []);

  const { trimmed } = measureName(company);
  const name = trimmed || "Votre entreprise";
  const initials = trimmed === "" ? undefined : initialsOf(trimmed);
  return (
    <div
      inert
      aria-hidden="true"
      data-seen-product=""
      className="relative mt-10 ml-4 min-h-72 flex-1 overflow-hidden rounded-tl-[16px] border-t border-l border-divider shadow-xl lg:my-16 lg:ml-0 lg:rounded-l-[16px] lg:border-b"
    >
      <div className="absolute top-0 left-0 h-[calc(100%/0.86)] min-h-[45rem] w-[72rem] origin-top-left scale-[0.86] select-none">
        <FixedCompany company={NO_COMPANY}>
          <SidebarProvider style={MEASURES} className="h-full min-h-0 bg-sidebar">
            <AppSidebar
              seen
              path={addressOf(COMPANY, NO_COMPANY)}
              company={
                <div data-seen-company="" className="rounded-md outline-2 outline-offset-2 outline-ring">
                  <CompanyPlace label={COMPANIES.label} items={null}>
                    <CompanySquare>{initials && <span data-company-initials=""><ShownText>{initials}</ShownText></span>}</CompanySquare>
                    <div data-menu-company="" className="min-w-0 flex-1 text-left text-sm leading-tight">
                      <p className="font-medium *:block *:truncate">
                        <ShownText>{name}</ShownText>
                      </p>
                    </div>
                  </CompanyPlace>
                </div>
              }
              account={account}
              unfolded={false}
              onUnfold={() => {}}
            />
            <SidebarInset className="my-2 mr-2 overflow-hidden rounded-xl shadow-sm">
              <SiteHeader path="/" title={HOME} create={shownMenu().create} busy={false} />
              <PageColumns nested inProduct>
                <NoSite />
              </PageColumns>
            </SidebarInset>
          </SidebarProvider>
        </FixedCompany>
      </div>
    </div>
  );
}
