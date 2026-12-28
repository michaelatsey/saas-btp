"use client";

import { ChevronDown, LoaderCircle, Menu as MenuIcon } from "lucide-react";
import Link, { useLinkStatus } from "next/link";
import { createContext, type ReactNode, useContext, useEffect, useId, useState } from "react";

import { Mark } from "@/components/mark";
import { Button } from "@/components/ui/button";
import { Sheet, SheetContent, SheetTitle, SheetTrigger } from "@/components/ui/sheet";
import {
  SidebarContent,
  SidebarFooter,
  SidebarGroup,
  SidebarGroupLabel,
  SidebarHeader,
  SidebarMenu,
  SidebarMenuButton,
  SidebarMenuItem,
} from "@/components/ui/sidebar";
import { PRODUCT_NAME } from "@/lib/product";

import { isFold, type MenuEntry, type MenuFold, shownMenu } from "./menu-entries";
import { WHILE_INSIDE_MENU } from "./outside-menu";

const ChoiceContext = createContext<() => void>(() => {});

/** What a choice in the menu does besides its own effect: it closes the phone's menu. */
export const useMenuChoice = () => useContext(ChoiceContext);

export type MenuParts = {
  path: string;
  /** The company's name, once it may be shown. */
  company: ReactNode;
  account: ReactNode;
  /** Whether « Sécurité » is unfolded; one state for the two places the menu is drawn in. */
  unfolded: boolean;
  onUnfold: (unfolded: boolean) => void;
};

/** Shown beside the entry pressed while its page is slow to come. */
function Coming() {
  const { pending } = useLinkStatus();
  return pending ? (
    <LoaderCircle aria-hidden="true" data-entry-pending="" className="ml-auto animate-spin transition-opacity delay-150 duration-150 motion-reduce:animate-none motion-reduce:transition-none starting:opacity-0" />
  ) : null;
}

function Entry({ entry: { path: to, label, Icon }, path }: { entry: MenuEntry; path: string }) {
  const chosen = useMenuChoice();
  return (
    <SidebarMenuItem>
      <SidebarMenuButton render={<Link href={to} prefetch={false} onClick={chosen} aria-current={to === path ? "page" : undefined} />}>
        <Icon aria-hidden="true" />
        {label}
        <Coming />
      </SidebarMenuButton>
    </SidebarMenuItem>
  );
}

function Fold({ fold: { label, Icon, entries }, path, unfolded, onUnfold }: { fold: MenuFold } & Pick<MenuParts, "path" | "unfolded" | "onUnfold">) {
  const id = useId();
  return (
    <SidebarMenuItem>
      <SidebarMenuButton type="button" aria-expanded={unfolded} aria-controls={id} onClick={() => onUnfold(!unfolded)}>
        <Icon aria-hidden="true" />
        {label}
        <ChevronDown aria-hidden="true" className={`ml-auto transition-transform motion-reduce:transition-none ${unfolded ? "rotate-180" : ""}`} />
      </SidebarMenuButton>
      <SidebarMenu id={id} hidden={!unfolded} className="mt-0.5 pl-6 touch:mt-5 [&[hidden]]:hidden">
        {entries.map((entry) => (
          <Entry key={entry.path} entry={entry} path={path} />
        ))}
      </SidebarMenu>
    </SidebarMenuItem>
  );
}

function MenuContent({ path, company, account, unfolded, onUnfold }: MenuParts) {
  const id = useId();
  return (
    <>
      <SidebarHeader>
        <p className="flex items-center gap-2.5 font-heading text-lg leading-none font-semibold">
          <Mark />
          {PRODUCT_NAME}
        </p>
        {company}
      </SidebarHeader>
      <SidebarContent>
        {shownMenu().groups.map(({ title, items }, index) => (
          <SidebarGroup key={index} role={title ? "group" : undefined} aria-labelledby={title ? `${id}-${index}` : undefined}>
            {title && <SidebarGroupLabel id={`${id}-${index}`}>{title}</SidebarGroupLabel>}
            <SidebarMenu>
              {items.map((item) =>
                isFold(item) ? (
                  <Fold key={item.label} fold={item} path={path} unfolded={unfolded} onUnfold={onUnfold} />
                ) : (
                  <Entry key={item.path} entry={item} path={path} />
                ),
              )}
            </SidebarMenu>
          </SidebarGroup>
        ))}
      </SidebarContent>
      <SidebarFooter>{account}</SidebarFooter>
    </>
  );
}

const LABEL = "Menu principal";

/** Where `lg:` begins. */
const WIDE = "(min-width: 64rem)";

/** From 64rem: beside the content, as high as the window. */
export function SideMenu(parts: MenuParts) {
  return (
    <nav aria-label={LABEL} data-side-menu="" className={`fixed inset-y-0 left-0 z-10 hidden w-64 flex-col border-r border-divider bg-sidebar text-sidebar-foreground lg:flex ${WHILE_INSIDE_MENU}`}>
      <MenuContent {...parts} />
    </nav>
  );
}

/** Below 64rem: the bar at the top, whose button opens the menu over the page. `busy`: what the account was asked is under way. */
export function MenuBar({ busy, ...parts }: MenuParts & { busy: boolean }) {
  const [open, setOpen] = useState(false);
  // A window made wide shows the other menu: this one, open and hidden, would still hold the page.
  useEffect(() => {
    if (!open) return;
    const wide = window.matchMedia(WIDE);
    const close = () => wide.matches && setOpen(false);
    wide.addEventListener("change", close);
    return () => wide.removeEventListener("change", close);
  }, [open]);
  return (
    <div className={`flex h-full items-center gap-4 px-5 ${WHILE_INSIDE_MENU}`}>
      <Sheet open={open} onOpenChange={setOpen}>
        <SheetTrigger render={<Button variant="outline" size="icon-lg" aria-label="Ouvrir le menu" aria-busy={busy} />}>
          {busy ? <LoaderCircle aria-hidden="true" className="animate-spin motion-reduce:animate-none" /> : <MenuIcon aria-hidden="true" />}
        </SheetTrigger>
        <SheetContent className={`lg:hidden ${WHILE_INSIDE_MENU}`} overlayClassName={`lg:hidden ${WHILE_INSIDE_MENU}`}>
          <SheetTitle className="sr-only">Menu</SheetTitle>
          <ChoiceContext value={() => setOpen(false)}>
            <nav aria-label={LABEL} className="flex min-h-0 flex-1 flex-col">
              <MenuContent {...parts} />
            </nav>
          </ChoiceContext>
        </SheetContent>
      </Sheet>
      <p data-product="" className="flex items-center gap-2.5 font-heading text-lg leading-none font-semibold">
        <Mark />
        {PRODUCT_NAME}
      </p>
    </div>
  );
}
