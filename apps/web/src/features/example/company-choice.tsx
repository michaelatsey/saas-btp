"use client";

import Link from "next/link";
import { Fragment } from "react";

import { useMenuChoice } from "@/components/app-sidebar";
import { CompanyPlace, CompanySquare, ITEM_FOCUS } from "@/components/company-place";
import { DropdownMenuGroup, DropdownMenuLabel, DropdownMenuRadioGroup, DropdownMenuRadioItem, DropdownMenuSeparator } from "@/components/ui/dropdown-menu";
import { initialsOf } from "@/lib/initials";

import { COMPANIES, placeIn, shortPlaceIn } from "./companies";
import { usePlace } from "./example-layout";
import { leadsTo } from "./places";

const GROUPS = [
  { title: "Mon entreprise", companies: COMPANIES.filter(({ own }) => own) },
  { title: "J'interviens chez", companies: COMPANIES.filter(({ own }) => !own) },
];

/** The company's place in the example's menu, and the choice of another one, with the person's place in each. */
export function CompanyChoice() {
  const place = usePlace();
  const chosen = useMenuChoice();
  const { company } = place;
  return (
    <CompanyPlace
      label={company.name}
      items={
        <DropdownMenuRadioGroup value={company.slug}>
          {GROUPS.map(({ title, companies }, index) => (
            <Fragment key={title}>
              {index > 0 && <DropdownMenuSeparator />}
              <DropdownMenuGroup>
                <DropdownMenuLabel>{title}</DropdownMenuLabel>
                {companies.map((one) => (
                  <DropdownMenuRadioItem closeOnClick key={one.slug} value={one.slug} className={ITEM_FOCUS} render={<Link href={leadsTo(place, { company: one })} prefetch={false} />} onClick={chosen}>
                    <div>
                      <p className="font-medium">{one.name}</p>
                      <p className="text-xs">{placeIn(one)}</p>
                    </div>
                  </DropdownMenuRadioItem>
                ))}
              </DropdownMenuGroup>
            </Fragment>
          ))}
        </DropdownMenuRadioGroup>
      }
    >
      <CompanySquare label="Entreprise">{initialsOf(company.name)}</CompanySquare>
      <div className="min-w-0 flex-1 text-left text-sm leading-tight">
        <p className="truncate font-medium">{company.name}</p>
        <p className="truncate text-xs">{shortPlaceIn(company)}</p>
      </div>
    </CompanyPlace>
  );
}
