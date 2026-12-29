"use client";

import { usePathname } from "next/navigation";
import { type CSSProperties, type ReactNode, useState } from "react";

import { AppSidebar } from "@/components/app-sidebar";
import { isFold } from "@/components/menu-entries";
import { OutsideMenuContext } from "@/components/outside-menu";
import { PageColumns, PageFrame, PageHeader } from "@/components/page-layout";
import { useShownMenu } from "@/components/shown-menu";
import { SiteHeader } from "@/components/site-header";
import { SidebarInset, SidebarProvider } from "@/components/ui/sidebar";
import { STATEMENT } from "@/lib/product";
import type { SignInState } from "@/server/data/access-platform";

import { AccountMenu } from "./account-menu";
import { SessionMenu, useSessionActions } from "./session-actions";

/** The measures of shadcn/ui's `dashboard-01`. */
const MEASURES = { "--sidebar-width": "calc(var(--spacing) * 72)", "--header-height": "calc(var(--spacing) * 12)" } as CSSProperties;

type Parts = { state: SignInState; menuOpen: boolean; company: ReactNode; service?: ReactNode; children: ReactNode };

/**
 * The layout around the content, whatever the account's state: the product's, with its menu, for a signed-in
 * person, until `children` says that they have no company or that their session is over; the sign-in pages'
 * otherwise. One component for both, so that what the account's actions answered, an open menu and the focus
 * outlive what the page learns.
 */
export function AccountFrame({ state, menuOpen, company, service, children }: Parts) {
  const path = usePathname();
  const actions = useSessionActions();
  const [outside, setOutside] = useState(false);
  const inProduct = state === "signed-in" && !outside;

  // Unfolded on arriving at one of its pages, then as the person leaves it.
  const { groups, account, title, trail, create } = useShownMenu(path);
  const inFold = groups.some(({ items }) => items.some((item) => isFold(item) && item.entries.some((entry) => entry.path === path)));
  const [fold, setFold] = useState({ path, unfolded: inFold });
  if (fold.path !== path) setFold({ path, unfolded: fold.unfolded || inFold });

  const menu = {
    path,
    groups,
    company,
    unfolded: fold.unfolded,
    onUnfold: (unfolded: boolean) => setFold({ path, unfolded }),
    account: <AccountMenu path={path} entries={account} actions={actions} />,
  };
  // Never an invitation to create a company for a person who may have one (BP001-AC-26).
  const sentence = state === "unavailable" ? STATEMENT.company : STATEMENT.invitation;
  return (
    <OutsideMenuContext value={setOutside}>
      <SidebarProvider defaultOpen={menuOpen} style={MEASURES}>
        {inProduct && <AppSidebar {...menu} />}
        {/* The same elements in both layouts, so that what they hold keeps its state; the page's landmarks change place. */}
        <SidebarInset role={inProduct ? undefined : "none"} data-sign-in-state={state}>
          <PageFrame foot={!inProduct && service}>
            <PageHeader
              bar={inProduct ? <SiteHeader title={title} trail={trail} create={create} busy={actions.pending} /> : undefined}
              account={<SessionMenu state={state} actions={actions} />}
              message={actions.message}
              service={inProduct && service}
            />
            <PageColumns nested inProduct={inProduct} sentence={sentence}>
              {children}
            </PageColumns>
          </PageFrame>
        </SidebarInset>
      </SidebarProvider>
    </OutsideMenuContext>
  );
}
