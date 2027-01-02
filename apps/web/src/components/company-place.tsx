"use client";

import { ChevronsUpDown } from "lucide-react";
import type { ComponentProps, ReactNode } from "react";

import { useTooltip } from "./app-sidebar";
import { MENU } from "./menu-entries";
import { SidebarMenuButton } from "./ui/sidebar";

/** « Mes entreprises », to which the company's place leads: it says so without a name to show. */
export const [COMPANIES] = MENU.company;

/** The square that stands for a company: its initials, or an icon. `label` stands for what it holds, which is not read out. */
export function CompanySquare({ label, children }: { label?: string; children?: ReactNode }) {
  return (
    <div
      {...(label ? { role: "img", "aria-label": label } : { "aria-hidden": true })}
      className="flex size-7.5 shrink-0 items-center justify-center rounded-md bg-primary text-xs font-semibold text-primary-foreground [&_svg]:size-4"
    >
      {children ?? <COMPANIES.Icon aria-hidden="true" />}
    </div>
  );
}

/**
 * The company's place in the menu: a card that holds `children`, the company or what stands for it. Folded to its icons,
 * the menu shows the square alone, without the card's edge.
 */
export function CompanyPlace({ children, className, ...button }: ComponentProps<"button">) {
  const tooltip = useTooltip(COMPANIES.label);
  return (
    // The button itself takes the press: React drops one made on `children` while they are first read.
    <SidebarMenuButton
      size="lg"
      tooltip={tooltip}
      data-company-place=""
      className={`h-auto min-h-13 gap-2.5 rounded-lg border border-border bg-card *:pointer-events-none hover:bg-muted active:bg-muted aria-expanded:bg-muted group-data-[collapsible=icon]:min-h-0 group-data-[collapsible=icon]:justify-center group-data-[collapsible=icon]:border-transparent group-data-[collapsible=icon]:bg-transparent ${className ?? ""}`}
      {...button}
    >
      {children}
      <ChevronsUpDown aria-hidden="true" className="ml-auto group-data-[collapsible=icon]:hidden" />
    </SidebarMenuButton>
  );
}

/** The name on one line, the one part that is cut; `under` it, what is said of the company, always whole. */
export function PlaceText({ name, under }: { name: ReactNode; under?: ReactNode }) {
  return (
    <div data-menu-company="" className="leading-tight">
      <p data-cut-name="" className="truncate font-medium *:block *:truncate">
        {name}
      </p>
      {under && <p className="text-[12.5px] wrap-anywhere text-muted-foreground">{under}</p>}
    </div>
  );
}
