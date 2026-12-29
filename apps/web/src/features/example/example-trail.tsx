"use client";

import { ChevronsUpDown } from "lucide-react";
import Link from "next/link";
import { Fragment } from "react";

import { PageTitle } from "@/components/page-title";
import { Breadcrumb, BreadcrumbItem, BreadcrumbLink, BreadcrumbList, BreadcrumbPage, BreadcrumbSeparator } from "@/components/ui/breadcrumb";
import { Button, buttonVariants } from "@/components/ui/button";

import { address, type Place, titleOf } from "./places";
import { allSites, SiteChoice } from "./site-choice";

/**
 * Where the person is, in the site header: the company, the site if any, and the page, which is the page's title. On a
 * narrow screen, the site and the company, which open the choice of a site; the title is then in the content.
 */
export function ExampleTrail({ place }: { place: Place }) {
  const { company, site } = place;
  const title = titleOf(place);
  const steps = [{ name: company.name, path: address({ company }) }, ...(site ? [{ name: site.name, path: address({ company, site }) }] : [])];
  return (
    <>
      <Breadcrumb className="hidden lg:block">
        <BreadcrumbList>
          {steps.map(({ name, path }) => (
            <Fragment key={path}>
              <BreadcrumbItem>
                {/* The variants of `Button`: a link as high as its text alone would be too small a target. */}
                <BreadcrumbLink className={buttonVariants({ variant: "ghost", size: "sm" })} render={<Link href={path} prefetch={false} />}>
                  {name}
                </BreadcrumbLink>
              </BreadcrumbItem>
              <BreadcrumbSeparator />
            </Fragment>
          ))}
          <BreadcrumbItem>
            <PageTitle key={title} inHeader>
              <BreadcrumbPage>{title}</BreadcrumbPage>
            </PageTitle>
          </BreadcrumbItem>
        </BreadcrumbList>
      </Breadcrumb>
      <div className="min-w-0 lg:hidden">
        <SiteChoice trigger={<Button variant="ghost" size="sm" data-site-header="" className="max-w-full" />}>
          <span className="truncate">
            {site?.name ?? allSites(place)}, {company.name}
          </span>
          <ChevronsUpDown aria-hidden="true" data-icon="inline-end" />
        </SiteChoice>
      </div>
    </>
  );
}

/** The page's title in its content, where the header has no room for it. */
export function NarrowTitle({ title }: { title: string }) {
  return (
    <div className="lg:hidden">
      <PageTitle key={title}>{title}</PageTitle>
    </div>
  );
}
