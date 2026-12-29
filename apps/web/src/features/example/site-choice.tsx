"use client";

import { Popover as PopoverPrimitive } from "@base-ui/react/popover";
import { ChevronsUpDown, HardHat } from "lucide-react";
import { useRouter } from "next/navigation";
import { type ReactElement, type ReactNode, useState } from "react";

import { useMenuChoice, useTooltip } from "@/components/app-sidebar";
import { Button } from "@/components/ui/button";
import { Command, CommandEmpty, CommandGroup, CommandInput, CommandItem, CommandList } from "@/components/ui/command";
import { Popover, PopoverContent, PopoverTrigger } from "@/components/ui/popover";
import { SidebarMenu, SidebarMenuButton, SidebarMenuItem, useSidebar } from "@/components/ui/sidebar";

import { usePlace } from "./example-layout";
import { may, sitesSeen } from "./permissions";
import { leadsTo, type Scope } from "./places";

/** The words for every site the person sees. */
export const allSites = ({ company }: Scope) => (may(company, "see-all-sites") ? "Tous les chantiers" : "Tous mes chantiers");

/** A name as it is typed in a hurry: « ecole » finds « École ». */
const plain = (name: string) => name.normalize("NFD").replace(/\p{M}/gu, "");

/** The choice of a site, opened by `trigger`. Modal, so that a press outside only closes it. */
export function SiteChoice({ trigger, side, children }: { trigger: ReactElement; side?: "right" | "bottom"; children: ReactNode }) {
  const place = usePlace();
  const router = useRouter();
  const chosen = useMenuChoice();
  const [open, setOpen] = useState(false);
  const { company, site: present } = place;
  const choices = [{ name: allSites(place), site: undefined }, ...sitesSeen(company).map((site) => ({ name: site.name, site }))];
  const choose = (scope: Scope) => {
    setOpen(false);
    chosen();
    router.push(leadsTo(place, scope));
  };
  return (
    <Popover modal open={open} onOpenChange={setOpen}>
      <PopoverTrigger render={trigger}>{children}</PopoverTrigger>
      <PopoverContent aria-label="Choisir un chantier" side={side} align="start">
        {/* The rules of the pages after signing in: a ring for the focus, around the whole field with its icon; in it, the height of the frame for the press, and 16px on a phone, whose browser would zoom. */}
        <Command label="Chercher un chantier" className="**:data-[slot=input-group]:focus-within:ring-2 **:data-[slot=input-group]:focus-within:ring-ring">
          <CommandInput placeholder="Chercher un chantier" className="self-stretch text-base lg:text-sm" />
          <CommandList label="Chantiers">
            <CommandEmpty>Aucun chantier à ce nom.</CommandEmpty>
            <CommandGroup>
              {choices.map(({ name, site }) => (
                <CommandItem
                  key={site?.slug ?? ""}
                  value={name}
                  keywords={[plain(name)]}
                  data-checked={!place.refused && site === present}
                  // The tick, told to a screen reader: `aria-selected` is the option that the keyboard is on.
                  aria-current={!place.refused && site === present ? "true" : undefined}
                  className="data-selected:ring-2 data-selected:ring-ring"
                  onSelect={() => choose({ company, site })}
                >
                  {name}
                </CommandItem>
              ))}
            </CommandGroup>
          </CommandList>
        </Command>
        {/* Base UI keeps the focus in a modal popover only when it holds this button, which shadcn/ui's popover does not give. */}
        <PopoverPrimitive.Close render={<Button variant="ghost" />}>Fermer</PopoverPrimitive.Close>
      </PopoverContent>
    </Popover>
  );
}

/** The site's place in the menu, under the company's. */
export function SitePlace() {
  const place = usePlace();
  const { isMobile } = useSidebar();
  const name = place.site?.name ?? allSites(place);
  const tooltip = useTooltip(name);
  return (
    <SidebarMenu>
      <SidebarMenuItem>
        <SiteChoice side={isMobile ? "bottom" : "right"} trigger={<SidebarMenuButton data-site-place="" tooltip={tooltip} className="aria-expanded:bg-sidebar-accent" />}>
          <HardHat aria-hidden="true" />
          <span>{name}</span>
          <ChevronsUpDown aria-hidden="true" className="ml-auto" />
        </SiteChoice>
      </SidebarMenuItem>
    </SidebarMenu>
  );
}
