"use client";

import { ChevronRight, CirclePlus, LoaderCircle, Mail } from "lucide-react";
import Link, { useLinkStatus } from "next/link";
import type { ReactNode } from "react";

import { Button } from "@/components/ui/button";
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from "@/components/ui/collapsible";
import {
  Sidebar,
  SidebarContent,
  SidebarFooter,
  SidebarGroup,
  SidebarGroupContent,
  SidebarGroupLabel,
  SidebarHeader,
  SidebarMenu,
  SidebarMenuButton,
  SidebarMenuItem,
  SidebarMenuSub,
  SidebarMenuSubButton,
  SidebarMenuSubItem,
  useSidebar,
} from "@/components/ui/sidebar";
import { PRODUCT_NAME } from "@/lib/product";

import { Mark } from "./mark";
import { isFold, type MenuEntry, type MenuFold, shownMenu } from "./menu-entries";
import { WHILE_INSIDE_MENU } from "./outside-menu";

// The composition of shadcn/ui's `dashboard-01` (header, quick action, groups, second group at the bottom, account)
// and, for what unfolds, of its `sidebar-07` (ADR-ARCH-093), filled from the menu's one list.

/** What a choice in the menu does besides its own effect: it closes the phone's menu. */
export function useMenuChoice() {
  const { setOpenMobile } = useSidebar();
  return () => setOpenMobile(false);
}

/** Shown beside the entry pressed while its page is slow to come. */
function Coming() {
  const { pending } = useLinkStatus();
  return pending ? <LoaderCircle aria-hidden="true" data-entry-pending="" className="ml-auto animate-spin motion-reduce:animate-none" /> : null;
}

/** The link of an entry; `chosen` closes the phone's menu. */
const entryLink = (to: string, path: string, chosen: () => void) => (
  <Link href={to} prefetch={false} onClick={chosen} aria-current={to === path ? "page" : undefined} />
);

function Entry({ entry: { path: to, label, Icon }, path }: { entry: MenuEntry; path: string }) {
  const chosen = useMenuChoice();
  return (
    <SidebarMenuItem>
      <SidebarMenuButton tooltip={label} isActive={to === path} render={entryLink(to, path, chosen)}>
        <Icon aria-hidden="true" />
        <span>{label}</span>
        <Coming />
      </SidebarMenuButton>
    </SidebarMenuItem>
  );
}

function Fold({ fold: { label, Icon, entries }, path, unfolded, onUnfold }: { fold: MenuFold } & Pick<Parts, "path" | "unfolded" | "onUnfold">) {
  const chosen = useMenuChoice();
  return (
    <Collapsible open={unfolded} onOpenChange={onUnfold} className="group/collapsible" render={<SidebarMenuItem />}>
      <CollapsibleTrigger render={<SidebarMenuButton tooltip={label} />}>
        <Icon aria-hidden="true" />
        <span>{label}</span>
        <ChevronRight aria-hidden="true" className="ml-auto transition-transform duration-200 group-data-open/collapsible:rotate-90" />
      </CollapsibleTrigger>
      <CollapsibleContent>
        <SidebarMenuSub>
          {entries.map(({ path: to, label: word }) => (
            <SidebarMenuSubItem key={to}>
              <SidebarMenuSubButton isActive={to === path} render={entryLink(to, path, chosen)}>
                <span>{word}</span>
                <Coming />
              </SidebarMenuSubButton>
            </SidebarMenuSubItem>
          ))}
        </SidebarMenuSub>
      </CollapsibleContent>
    </Collapsible>
  );
}

type Parts = {
  path: string;
  /** The company's name, once it may be shown. */
  company: ReactNode;
  account: ReactNode;
  /** Whether « Sécurité » is unfolded, kept above the menu, which a phone takes away when it closes. */
  unfolded: boolean;
  onUnfold: (unfolded: boolean) => void;
};

export function AppSidebar({ path, company, account, unfolded, onUnfold }: Parts) {
  const chosen = useMenuChoice();
  const { create, inbox, groups, secondary } = shownMenu();
  return (
    <Sidebar collapsible="offcanvas" variant="inset" className={WHILE_INSIDE_MENU}>
      <nav aria-label="Menu principal" data-side-menu="" className="flex min-h-0 flex-1 flex-col">
        <SidebarHeader>
          <SidebarMenu>
            <SidebarMenuItem className="flex items-center gap-2 p-1.5">
              <Mark />
              {/* In the place of the company's name when there is none to show, or several. */}
              <span className="text-base font-semibold [&:has(~[data-kept-place])]:hidden">{PRODUCT_NAME}</span>
              {company}
            </SidebarMenuItem>
          </SidebarMenu>
        </SidebarHeader>
        <SidebarContent>
          {groups.map(({ title, items }, index) => (
            <SidebarGroup key={index} role={title ? "group" : undefined} aria-label={title}>
              {title && <SidebarGroupLabel>{title}</SidebarGroupLabel>}
              <SidebarGroupContent className="flex flex-col gap-2">
                {index === 0 && (
                  <SidebarMenu>
                    <SidebarMenuItem className="flex items-center gap-2">
                      <SidebarMenuButton
                        tooltip={create.label}
                        className="min-w-8 bg-primary text-primary-foreground duration-200 ease-linear hover:bg-primary/90 hover:text-primary-foreground active:bg-primary/90 active:text-primary-foreground"
                        render={<Link href={create.path} prefetch={false} onClick={chosen} />}
                      >
                        <CirclePlus aria-hidden="true" />
                        <span>{create.label}</span>
                      </SidebarMenuButton>
                      {inbox && (
                        <Button
                          size="icon"
                          variant="outline"
                          className="size-8 group-data-[collapsible=icon]:opacity-0"
                          nativeButton={false}
                          render={entryLink(inbox.path, path, chosen)}
                        >
                          <Mail aria-hidden="true" />
                          <span className="sr-only">{inbox.label}</span>
                        </Button>
                      )}
                    </SidebarMenuItem>
                  </SidebarMenu>
                )}
                <SidebarMenu>
                  {items.map((item) =>
                    isFold(item) ? (
                      <Fold key={item.label} fold={item} path={path} unfolded={unfolded} onUnfold={onUnfold} />
                    ) : (
                      <Entry key={item.path} entry={item} path={path} />
                    ),
                  )}
                </SidebarMenu>
              </SidebarGroupContent>
            </SidebarGroup>
          ))}
          <SidebarGroup className="mt-auto">
            <SidebarGroupContent>
              <SidebarMenu>
                {secondary.map((entry) => (
                  <Entry key={entry.path} entry={entry} path={path} />
                ))}
              </SidebarMenu>
            </SidebarGroupContent>
          </SidebarGroup>
        </SidebarContent>
        <SidebarFooter>{account}</SidebarFooter>
      </nav>
    </Sidebar>
  );
}
