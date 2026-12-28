"use client";

import { usePathname } from "next/navigation";
import { type ReactNode, useState } from "react";

import { useWatchedNames } from "@/components/fresh-names";
import { isFold, MENU } from "@/components/menu-entries";
import { OutsideMenuContext } from "@/components/outside-menu";
import { PageColumns, PageFrame, PageHeader } from "@/components/page-layout";
import { MenuBar, SideMenu } from "@/components/product-menu";
import { STATEMENT } from "@/lib/product";
import type { SignInState } from "@/server/data/access-platform";

import { AccountMenu } from "./account-menu";
import { SessionMenu, useSessionActions } from "./session-actions";

const FOLDED = MENU.groups.flatMap(({ items }) => items.filter(isFold).flatMap(({ entries }) => entries.map(({ path }) => path)));

type Parts = { state: SignInState; company: ReactNode; service: ReactNode; children: ReactNode };

/**
 * The layout around the content, whatever the account's state: the product's, with its menu, for a signed-in
 * person, until `children` says that they have no company or that their session is over; the sign-in pages'
 * otherwise. One component for both, so that what the account's actions answered, an open menu and the focus
 * outlive what the page learns.
 */
export function AccountFrame({ state, company, service, children }: Parts) {
  const path = usePathname();
  const actions = useSessionActions();
  const [outside, setOutside] = useState(false);
  const inProduct = state === "signed-in" && !outside;
  useWatchedNames(inProduct);

  // Unfolded on arriving at one of its pages, then as the person leaves it.
  const [fold, setFold] = useState({ path, unfolded: FOLDED.includes(path) });
  if (fold.path !== path) setFold({ path, unfolded: fold.unfolded || FOLDED.includes(path) });

  const menu = {
    path,
    company,
    unfolded: fold.unfolded,
    onUnfold: (unfolded: boolean) => setFold({ path, unfolded }),
    account: <AccountMenu path={path} actions={actions} />,
  };
  // Never an invitation to create a company for a person who may have one (BP001-AC-26).
  const sentence = state === "unavailable" ? STATEMENT.company : STATEMENT.invitation;
  return (
    <OutsideMenuContext value={setOutside}>
      <PageFrame foot={!inProduct && service}>
        <div className={`flex flex-1 flex-col ${inProduct ? "lg:pl-64" : ""}`} data-sign-in-state={state}>
          {inProduct && <SideMenu {...menu} />}
          <PageHeader
            bar={inProduct ? <MenuBar busy={actions.pending} {...menu} /> : undefined}
            account={<SessionMenu state={state} actions={actions} />}
            message={actions.message}
            service={inProduct && service}
          />
          <PageColumns inProduct={inProduct} sentence={sentence}>
            {children}
          </PageColumns>
        </div>
      </PageFrame>
    </OutsideMenuContext>
  );
}
