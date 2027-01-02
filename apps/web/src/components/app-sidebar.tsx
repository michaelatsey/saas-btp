"use client";

import { ChevronRight, LoaderCircle } from "lucide-react";
import Link, { useLinkStatus } from "next/link";
import type { CSSProperties, ReactNode } from "react";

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
import { Skeleton } from "@/components/ui/skeleton";
import { addressOf } from "@/lib/company-address";
import { PRODUCT_NAME } from "@/lib/product";

import { ForCompany } from "./for-company";
import { Mark } from "./mark";
import { isFold, type MenuEntry, type MenuFold, type MenuGroup, needsCompany, shownMenu } from "./menu-entries";
import { WHILE_INSIDE_MENU } from "./outside-menu";

// The composition of shadcn/ui's `dashboard-01` (header, groups, account) and, for the
// company, what unfolds and the menu folded to its icons, of its `sidebar-07` (ADR-ARCH-093), filled from the menu's
// one list.

/** The measures of the menu and of the site header, those of shadcn/ui's `dashboard-01`. */
export const MEASURES = { "--sidebar-width": "calc(var(--spacing) * 72)", "--header-height": "calc(var(--spacing) * 12)" } as CSSProperties;

/** 4px between two entries that follow each other, as shadcn/ui's own dashboard shows them. */
const RHYTHM = "gap-1";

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
            <SidebarMenuSubItem key={word}>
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

/** The place of an entry while nobody knows yet to which company it leads: as high as it, and nothing to press. */
const Place = ({ className }: { className: string }) => <Skeleton className={`motion-reduce:animate-none ${className}`} />;

function ItemPlace({ item, unfolded }: { item: MenuEntry | MenuFold; unfolded: boolean }) {
  return (
    <SidebarMenuItem aria-hidden="true" data-entry-place="">
      <Place className="h-8" />
      {isFold(item) && unfolded && (
        <SidebarMenuSub>
          {item.entries.map(({ label }) => (
            <li key={label}>
              <Place className="h-7" />
            </li>
          ))}
        </SidebarMenuSub>
      )}
    </SidebarMenuItem>
  );
}

type Folding = Pick<Parts, "path" | "unfolded" | "onUnfold">;

/** An item of the menu, for the company it leads to. Its key is its words: an address changes with the company, and the focus stays. */
function Item({ item, companyId, ...folding }: { item: MenuEntry | MenuFold; companyId?: string } & Folding) {
  const led = (entry: MenuEntry): MenuEntry => (companyId === undefined ? entry : { ...entry, path: addressOf(entry.path, companyId) });
  return isFold(item) ? <Fold fold={{ ...item, entries: item.entries.map(led) }} {...folding} /> : <Entry entry={led(item)} path={folding.path} />;
}

function Group({ title, children }: { title?: string; children: ReactNode }) {
  return (
    <SidebarGroup role={title ? "group" : undefined} aria-label={title}>
      {/* Folded, shadcn/ui's label is unseen but lies over the last entry of the group above: it lets the press through. */}
      {title && <SidebarGroupLabel className="group-data-[collapsible=icon]:pointer-events-none">{title}</SidebarGroupLabel>}
      <SidebarGroupContent>
        <SidebarMenu className={RHYTHM}>{children}</SidebarMenu>
      </SidebarGroupContent>
    </SidebarGroup>
  );
}

/** A group of the menu. What needs no company is outside the wait, so that the focus on it stays when the read ends. */
function Entries({ group: { title, items }, ...folding }: { group: MenuGroup } & Folding) {
  const place = (item: MenuEntry | MenuFold) => <ItemPlace key={item.label} item={item} unfolded={folding.unfolded} />;
  if (items.every(needsCompany)) {
    return (
      <ForCompany waiting={<Group title={title}>{items.map(place)}</Group>}>
        {(companyId) => (
          <Group title={title}>
            {items.map((item) => (
              <Item key={item.label} item={item} companyId={companyId} {...folding} />
            ))}
          </Group>
        )}
      </ForCompany>
    );
  }
  return (
    <Group title={title}>
      {items.map((item) =>
        needsCompany(item) ? (
          <ForCompany key={item.label} waiting={place(item)}>
            {(companyId) => <Item item={item} companyId={companyId} {...folding} />}
          </ForCompany>
        ) : (
          <Item key={item.label} item={item} {...folding} />
        ),
      )}
    </Group>
  );
}

type Parts = {
  path: string;
  /** The company's place, under the product's name. */
  company: ReactNode;
  account: ReactNode;
  /** Whether « Sécurité » is unfolded, kept above the menu, which a phone takes away when it closes. */
  unfolded: boolean;
  onUnfold: (unfolded: boolean) => void;
  /** Seen inside another page, not used: always open and in its place, on a phone too. */
  seen?: boolean;
};

export function AppSidebar({ path, company, account, unfolded, onUnfold, seen = false }: Parts) {
  const { groups } = shownMenu();
  return (
    <Sidebar collapsible={seen ? "none" : "icon"} variant="inset" className={WHILE_INSIDE_MENU}>
      <nav aria-label="Menu principal" data-side-menu="" className="flex min-h-0 flex-1 flex-col">
        <SidebarHeader>
          <SidebarMenu className={RHYTHM}>
            <SidebarMenuItem>
              {/* As `dashboard-01` draws its first line, but no link: it takes no press. */}
              <SidebarMenuButton className="pointer-events-none data-[slot=sidebar-menu-button]:p-1.5!" render={<div />}>
                <Mark className="size-5!" />
                <span className="text-base font-semibold">{PRODUCT_NAME}</span>
              </SidebarMenuButton>
            </SidebarMenuItem>
          </SidebarMenu>
          {company}
        </SidebarHeader>
        <SidebarContent>
          {groups.map((group, index) => (
            <Entries key={index} group={group} path={path} unfolded={unfolded} onUnfold={onUnfold} />
          ))}
        </SidebarContent>
        <SidebarFooter>{account}</SidebarFooter>
      </nav>
      {!seen && <SidebarRail />}
    </Sidebar>
  );
}
