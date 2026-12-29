"use client";

import { EllipsisVertical } from "lucide-react";
import Link from "next/link";
import { useTheme } from "next-themes";

import { useMenuChoice, useTooltip } from "@/components/app-sidebar";
import type { MenuEntry } from "@/components/menu-entries";
import { WHILE_INSIDE_MENU } from "@/components/outside-menu";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuGroup,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import { SidebarMenu, SidebarMenuButton, SidebarMenuItem, useSidebar } from "@/components/ui/sidebar";

import { AccountIcon, type SessionActions, SessionItems } from "./session-actions";

/** next-themes keeps the choice on the device; without one, the device's setting holds. */
const APPEARANCES = [
  ["light", "Clair"],
  ["dark", "Sombre"],
  ["system", "Comme l'appareil"],
] as const;

/** The account, at the bottom of the product's menu, as `nav-user` of shadcn/ui's `dashboard-01`: its pages, the appearance, and what ends a session. */
export function AccountMenu({ path, entries, actions: { pending, run } }: { path: string; entries: MenuEntry[]; actions: SessionActions }) {
  const { theme, setTheme } = useTheme();
  const chosen = useMenuChoice();
  const { isMobile } = useSidebar();
  const tooltip = useTooltip("Votre compte");
  return (
    <SidebarMenu>
      <SidebarMenuItem>
    <DropdownMenu>
      <DropdownMenuTrigger render={<SidebarMenuButton size="lg" tooltip={tooltip} className="aria-expanded:bg-sidebar-accent" aria-busy={pending} />}>
        {/* In the place of the avatar, whose size it has: the menu folded to its icons shows it alone. */}
        <div className="flex aspect-square size-8 items-center justify-center">
          <AccountIcon pending={pending} />
        </div>
        <span className="truncate font-medium">Votre compte</span>
        <EllipsisVertical aria-hidden="true" className="ml-auto size-4" />
      </DropdownMenuTrigger>
      <DropdownMenuContent className={`w-fit min-w-56 ${WHILE_INSIDE_MENU}`} side={isMobile ? "bottom" : "right"} align="end" sideOffset={4}>
        <DropdownMenuGroup>
          {entries.map(({ path: to, label, Icon }) => (
            <DropdownMenuItem key={to} aria-current={to === path ? "page" : undefined} render={<Link href={to} prefetch={false} />} onClick={chosen}>
              <Icon aria-hidden="true" />
              {label}
            </DropdownMenuItem>
          ))}
        </DropdownMenuGroup>
        <DropdownMenuSeparator />
        <DropdownMenuRadioGroup
          value={theme}
          onValueChange={(value) => {
            setTheme(value);
            chosen();
          }}
        >
          <DropdownMenuLabel>Apparence</DropdownMenuLabel>
          {APPEARANCES.map(([value, label]) => (
            <DropdownMenuRadioItem key={value} value={value}>
              {label}
            </DropdownMenuRadioItem>
          ))}
        </DropdownMenuRadioGroup>
        <DropdownMenuSeparator />
        <DropdownMenuGroup>
          <SessionItems
            offers={["end-others", "sign-out"]}
            run={(action) => {
              chosen();
              run(action);
            }}
          />
        </DropdownMenuGroup>
      </DropdownMenuContent>
    </DropdownMenu>
      </SidebarMenuItem>
    </SidebarMenu>
  );
}
