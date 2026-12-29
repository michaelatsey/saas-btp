"use client";

import Link from "next/link";
import { usePathname } from "next/navigation";
import type { ReactNode } from "react";

import { useMenuChoice } from "@/components/app-sidebar";
import { COMPANIES, CompanyPlace, ITEM_FOCUS } from "@/components/company-place";
import { shownMenu } from "@/components/menu-entries";
import { DropdownMenuGroup, DropdownMenuItem } from "@/components/ui/dropdown-menu";

/**
 * The company's place in the product's menu. `children`: the company, or what stands for it (`./menu-company.tsx`).
 * They alone change with a read: the menu, once open, and the focus outlive it.
 * No name goes in the menu it opens, nor in its tooltip.
 */
export function CompanyMenu({ children }: { children: ReactNode }) {
  const path = usePathname();
  const chosen = useMenuChoice();
  const { company, example } = shownMenu();
  return (
    <CompanyPlace
      label={COMPANIES.label}
      items={
        <DropdownMenuGroup>
          {[...company, example].map(({ path: to, label, Icon }) => (
            <DropdownMenuItem key={to} className={ITEM_FOCUS} aria-current={to === path ? "page" : undefined} render={<Link href={to} prefetch={false} />} onClick={chosen}>
              <Icon aria-hidden="true" />
              {label}
            </DropdownMenuItem>
          ))}
        </DropdownMenuGroup>
      }
    >
      {children}
    </CompanyPlace>
  );
}
