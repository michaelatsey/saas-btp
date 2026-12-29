"use client";

import { ChevronsUpDown } from "lucide-react";
import type { ReactNode } from "react";

import { useTooltip } from "./app-sidebar";
import { MENU } from "./menu-entries";
import { WHILE_INSIDE_MENU } from "./outside-menu";
import { DropdownMenu, DropdownMenuContent, DropdownMenuTrigger } from "./ui/dropdown-menu";
import { SidebarMenu, SidebarMenuButton, SidebarMenuItem, useSidebar } from "./ui/sidebar";

/** « Mes entreprises », to which the company's place leads: it says so without a name to show. */
export const [COMPANIES] = MENU.company;

/** The focus of an item of the company's menu: only the items of the account's do without a ring (ADR-ARCH-093 decision 2). */
export const ITEM_FOCUS = "focus-visible:ring-2 focus-visible:ring-ring";

/** The square of the team switcher. `label` stands for what it holds, which is not read out. */
export function CompanySquare({ label, children }: { label?: string; children?: ReactNode }) {
  return (
    <div
      {...(label ? { role: "img", "aria-label": label } : { "aria-hidden": true })}
      className="flex aspect-square size-8 items-center justify-center rounded-lg bg-sidebar-primary text-sidebar-primary-foreground"
    >
      {children ?? <COMPANIES.Icon aria-hidden="true" />}
    </div>
  );
}

/**
 * The company's place in the menu, as the team switcher of shadcn/ui's `sidebar-07`. `children`: the company, or what
 * stands for it; `items`: the menu that it opens; `label`: its tooltip, once the menu is folded to its icons.
 */
export function CompanyPlace({ label, items, children }: { label: string; items: ReactNode; children: ReactNode }) {
  const { isMobile } = useSidebar();
  const tooltip = useTooltip(label);
  return (
    <SidebarMenu>
      <SidebarMenuItem>
        <DropdownMenu>
          {/* The button itself takes the press: React drops one made on `children` while they are first read. */}
          <DropdownMenuTrigger data-company-place="" render={<SidebarMenuButton size="lg" tooltip={tooltip} className="aria-expanded:bg-sidebar-accent *:pointer-events-none" />}>
            {children}
            <ChevronsUpDown aria-hidden="true" className="ml-auto" />
          </DropdownMenuTrigger>
          <DropdownMenuContent className={`w-fit ${WHILE_INSIDE_MENU}`} side={isMobile ? "bottom" : "right"} align="start" sideOffset={4}>
            {items}
          </DropdownMenuContent>
        </DropdownMenu>
      </SidebarMenuItem>
    </SidebarMenu>
  );
}
