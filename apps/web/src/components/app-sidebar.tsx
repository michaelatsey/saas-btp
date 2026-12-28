"use client";

import { ChevronRight, LoaderCircle } from "lucide-react";
import Link, { useLinkStatus } from "next/link";
import type { ReactNode } from "react";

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
  SidebarRail,
  useSidebar,
} from "@/components/ui/sidebar";
import { PRODUCT_NAME } from "@/lib/product";

import { Mark } from "./mark";
import { isFold, type MenuEntry, type MenuFold, shownMenu } from "./menu-entries";
import { WHILE_INSIDE_MENU } from "./outside-menu";

// The composition of shadcn/ui's `dashboard-01` (header, groups, second group at the bottom, account) and, for the
// company, what unfolds and the menu folded to its icons, of its `sidebar-07` (ADR-ARCH-093), filled from the menu's
// one list.

/** What a choice in the menu does besides its own effect: it closes the phone's menu. */
export function useMenuChoice() {
  const { setOpenMobile } = useSidebar();
  return () => setOpenMobile(false);
}

/**
 * An entry's name, for the menu folded to its icons. None on a phone, whose menu shows the words: shadcn/ui would keep the
 * tooltip unseen but open on the entry that has the focus, where it takes the Escape that closes the menu.
 */
export function useTooltip(label: string) {
  const { isMobile } = useSidebar();
  return isMobile ? undefined : label;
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
  const tooltip = useTooltip(label);
  return (
    <SidebarMenuItem>
      <SidebarMenuButton tooltip={tooltip} isActive={to === path} render={entryLink(to, path, chosen)}>
        <Icon aria-hidden="true" />
        <span>{label}</span>
        <Coming />
      </SidebarMenuButton>
    </SidebarMenuItem>
  );
}

function Fold({ fold: { label, Icon, entries }, path, unfolded, onUnfold }: { fold: MenuFold } & Pick<Parts, "path" | "unfolded" | "onUnfold">) {
  const chosen = useMenuChoice();
  const tooltip = useTooltip(label);
  const { state, isMobile, setOpen } = useSidebar();
  // Folded to its icons, the menu has no room for the entries: a press then opens it on them.
  const iconsOnly = state === "collapsed" && !isMobile;
  const change = (open: boolean) => {
    if (iconsOnly) setOpen(true);
    onUnfold(open);
  };
  const holdsCurrent = iconsOnly && entries.some(({ path: to }) => to === path);
  return (
    <Collapsible open={unfolded && !iconsOnly} onOpenChange={change} className="group/collapsible" render={<SidebarMenuItem />}>
      <CollapsibleTrigger render={<SidebarMenuButton tooltip={tooltip} isActive={holdsCurrent} aria-current={holdsCurrent ? "true" : undefined} />}>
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
  const { groups, secondary } = shownMenu();
  return (
    <Sidebar collapsible="icon" variant="inset" className={WHILE_INSIDE_MENU}>
      <nav aria-label="Menu principal" data-side-menu="" className="flex min-h-0 flex-1 flex-col">
        <SidebarHeader>
          <SidebarMenu>
            <SidebarMenuItem>
              {/* The team switcher of `sidebar-07`, which opens nothing while a person cannot change company: it takes no press. */}
              <SidebarMenuButton size="lg" className="pointer-events-none" render={<div />}>
                <div className="flex aspect-square size-8 items-center justify-center rounded-lg bg-sidebar-primary text-sidebar-primary-foreground">
                  <Mark plain />
                </div>
                {/* In the place of the company's name when there is none to show, or several. */}
                <span className="truncate font-medium [&:has(~[data-kept-place])]:hidden">{PRODUCT_NAME}</span>
                {company}
              </SidebarMenuButton>
            </SidebarMenuItem>
          </SidebarMenu>
        </SidebarHeader>
        <SidebarContent>
          {groups.map(({ title, items }, index) => (
            <SidebarGroup key={index} role={title ? "group" : undefined} aria-label={title}>
              {/* Folded, shadcn/ui's label is unseen but lies over the last entry of the group above: it lets the press through. */}
              {title && <SidebarGroupLabel className="group-data-[collapsible=icon]:pointer-events-none">{title}</SidebarGroupLabel>}
              <SidebarGroupContent>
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
      <SidebarRail />
    </Sidebar>
  );
}
