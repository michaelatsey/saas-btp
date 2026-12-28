"use client";

import { ChevronsUpDown } from "lucide-react";
import Link from "next/link";
import { useTheme } from "next-themes";

import { useMenuChoice } from "@/components/product-menu";
import { shownMenu } from "@/components/menu-entries";
import { WHILE_INSIDE_MENU } from "@/components/outside-menu";
import { Button } from "@/components/ui/button";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuGroup,
  DropdownMenuLabel,
  DropdownMenuLinkItem,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";

import { AccountIcon, type SessionActions, SessionItems } from "./session-actions";

/** next-themes keeps the choice on the device; without one, the device's setting holds. */
const APPEARANCES = [
  ["light", "Clair"],
  ["dark", "Sombre"],
  ["system", "Comme l'appareil"],
] as const;

/** The account, at the bottom of the product's menu: its pages, the appearance, and what ends a session. */
export function AccountMenu({ path, actions: { pending, run } }: { path: string; actions: SessionActions }) {
  const { theme, setTheme } = useTheme();
  const chosen = useMenuChoice();
  return (
    <DropdownMenu>
      <DropdownMenuTrigger render={<Button variant="outline" size="lg" className="w-full justify-start" aria-busy={pending} />}>
        <AccountIcon pending={pending} />
        Votre compte
        <ChevronsUpDown aria-hidden="true" className="ml-auto" />
      </DropdownMenuTrigger>
      <DropdownMenuContent side="top" className={WHILE_INSIDE_MENU}>
        <DropdownMenuGroup>
          {shownMenu().account.map(({ path: to, label, Icon }) => (
            <DropdownMenuLinkItem key={to} closeOnClick aria-current={to === path ? "page" : undefined} render={<Link href={to} prefetch={false} />} onClick={chosen}>
              <Icon aria-hidden="true" />
              {label}
            </DropdownMenuLinkItem>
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
  );
}
