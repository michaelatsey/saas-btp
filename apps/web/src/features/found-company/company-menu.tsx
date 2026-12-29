"use client";

import { ChevronsUpDown } from "lucide-react";
import Link from "next/link";
import { usePathname } from "next/navigation";
import type { ReactNode } from "react";

import { useMenuChoice, useTooltip } from "@/components/app-sidebar";
import { shownMenu } from "@/components/menu-entries";
import { WHILE_INSIDE_MENU } from "@/components/outside-menu";
import { DropdownMenu, DropdownMenuContent, DropdownMenuGroup, DropdownMenuItem, DropdownMenuTrigger } from "@/components/ui/dropdown-menu";
import { SidebarMenu, SidebarMenuButton, SidebarMenuItem, useSidebar } from "@/components/ui/sidebar";

import { COMPANIES } from "./menu-company";

/**
 * The company's place in the product's menu, as the team switcher of shadcn/ui's `sidebar-07`. `children`: the company, or
 * what stands for it (`./menu-company.tsx`). They alone change with a read: the menu, once open, and the focus outlive it.
 * No name goes in the menu it opens, nor in its tooltip.
 */
export function CompanyMenu({ children }: { children: ReactNode }) {
  const path = usePathname();
  const chosen = useMenuChoice();
  const { isMobile } = useSidebar();
  const tooltip = useTooltip(COMPANIES.label);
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
            <DropdownMenuGroup>
              {shownMenu().company.map(({ path: to, label, Icon }) => (
                // The ring: only the items of the account's menu do without one (ADR-ARCH-093 decision 2).
                <DropdownMenuItem
                  key={to}
                  className="focus-visible:ring-2 focus-visible:ring-ring"
                  aria-current={to === path ? "page" : undefined}
                  render={<Link href={to} prefetch={false} />}
                  onClick={chosen}
                >
                  <Icon aria-hidden="true" />
                  {label}
                </DropdownMenuItem>
              ))}
            </DropdownMenuGroup>
          </DropdownMenuContent>
        </DropdownMenu>
      </SidebarMenuItem>
    </SidebarMenu>
  );
}
