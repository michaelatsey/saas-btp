"use client";

import Link from "next/link";
import { useRouter } from "next/navigation";
import { useEffect, useLayoutEffect, useRef } from "react";

import { useReadAgain } from "@/components/fresh-names";
import { KeptPlace } from "@/components/kept-place";
import { ShownText } from "@/components/shown-text";
import { StatusBadge } from "@/components/status-badge";
import { addressOf, COMPANY } from "@/lib/company-address";
import { apartOf, type CompanyLabel } from "@/lib/company-label";
import type { Workspace } from "@/server/data/found-company";

import { FoundAnother } from "./found-another";
import { OpenCompany } from "./open-company";
import { useWorkspaces } from "./workspaces-context";

/** In the place of what is read. */
export function Waiting() {
  const { unreachable } = useReadAgain();
  return unreachable ? (
    <p>La connexion manque. Cette page sera relue dès son retour.</p>
  ) : (
    <StatusBadge status="waiting">Lecture en cours</StatusBadge>
  );
}

/**
 * The links of a list go with the names as soon as the tab is left: the focus comes back with them, if it has gone nowhere
 * else. `ids`: what the links are for, in their order, while they are shown.
 */
function useKeptFocus(ids: string[] | undefined) {
  const list = useRef<HTMLUListElement>(null);
  const focused = useRef<string>(undefined);
  const shown = ids?.join();
  useLayoutEffect(() => {
    if (!shown || document.activeElement !== document.body) return;
    const index = shown.split(",").findIndex((id) => id === focused.current);
    list.current?.querySelectorAll("a")[index]?.focus({ preventScroll: true });
  }, [shown]);
  return { list, keep: (id: string) => () => void (focused.current = id) };
}

type ListParts = { workspaces?: Workspace[]; companies?: CompanyLabel[]; several: boolean; linked?: boolean };

/** The word « espace » is for telling several apart: a person who has one reads the names alone. `linked`: each name opens its company. */
function List({ workspaces, companies, several, linked = false }: ListParts) {
  const { list, keep } = useKeptFocus(workspaces?.map(({ id }) => id));
  return (
    <KeptPlace className="max-w-xl" waiting={<Waiting />}>
      {workspaces && (
        <ul ref={list} className="divide-y divide-divider border-y border-divider">
          {workspaces.map(({ id, organizationId, name, company }) => {
            const label = companies?.find((one) => one.id === organizationId);
            // The workspace's name has a line of its own, or is the one shown.
            const apart = label && (label.mark === undefined ? undefined : apartOf({ ...label, workspace: undefined }));
            // A company that could not be read has the same name on each of its lines, its first workspace's.
            const shown = company ?? label?.name ?? name;
            const showsWorkspace = name !== shown || label?.workspace !== undefined || (several && company !== undefined);
            // All of it is in the link, so that two links never sound the same.
            const lines = (
              <>
                <span className={`block font-semibold ${linked ? "underline underline-offset-4" : ""}`}>
                  <ShownText>{shown}</ShownText>
                </span>
                {apart && (
                  <span className="block">
                    <ShownText>{apart}</ShownText>
                  </span>
                )}
                {showsWorkspace && (
                  <span className="block max-w-[50ch]">
                    <ShownText>{several ? `Espace de travail : ${name}` : name}</ShownText>
                  </span>
                )}
              </>
            );
            return (
              <li key={id} className="py-4 wrap-anywhere">
                {linked ? (
                  <Link
                    href={addressOf(COMPANY, organizationId)}
                    onFocus={keep(id)}
                    className="-my-1 inline-block max-w-full rounded-sm py-1 outline-none focus-visible:ring-2 focus-visible:ring-ring"
                  >
                    {lines}
                  </Link>
                ) : (
                  lines
                )}
              </li>
            );
          })}
        </ul>
      )}
    </KeptPlace>
  );
}

/**
 * `/`: a person's only company is opened, and several are offered, none chosen for them (ADR-ARCH-098 section 3). Only
 * a read made since they arrived here decides: Next.js keeps a former `/`, which may have known one company less.
 */
export function HomeContent() {
  const { companies, shown } = useWorkspaces("/");
  const router = useRouter();
  const only = companies?.length === 1 ? companies[0].id : undefined;
  useEffect(() => {
    if (only) router.replace(addressOf(COMPANY, only));
  }, [only, router]);

  const choice = only ? undefined : companies;
  const { list, keep } = useKeptFocus(choice?.map(({ id }) => id));
  return (
    <>
      <KeptPlace
        className="max-w-xl"
        waiting={
          // Said by a screen reader too: the title keeps the focus.
          <div role="status">
            <Waiting />
          </div>
        }
      >
        {choice && (
          <ul ref={list} className="flex flex-col gap-2">
            {choice.map((label) => (
              <li key={label.id}>
                <OpenCompany companyId={label.id} label={label} onFocus={keep(label.id)} />
              </li>
            ))}
          </ul>
        )}
      </KeptPlace>
      <FoundAnother shown={choice && shown} />
    </>
  );
}

/**
 * « Vue d'ensemble » of a company. `workspaces`: the identifiers of those that the person enters there, given by the page's
 * own read; their names are the layout's, as everywhere. Said when the person has others, to tell which these are.
 */
export function CompanyContent({ companyId, workspaces: own }: { companyId: string; workspaces: string[] }) {
  const { several, workspaces, companies } = useWorkspaces(addressOf(COMPANY, companyId));
  return (
    <>
      {several && <List several companies={companies} workspaces={workspaces?.filter(({ id }) => own.includes(id))} />}
      <NoSite />
    </>
  );
}

/** What a company's first page holds while it has no site. No name is in it: the founding page shows it too (`./seen-product.tsx`). */
export function NoSite() {
  return (
    <div className="flex max-w-xl flex-col gap-1">
      <p className="font-semibold">Aucun chantier pour le moment.</p>
      <p>Vos chantiers et vos contrôles sécurité s&apos;afficheront ici.</p>
    </div>
  );
}

/** « Mes entreprises »: every company and workspace the person can enter, then the choice to found another. */
export function CompaniesContent({ path }: { path: string }) {
  const { several, workspaces, companies, shown } = useWorkspaces(path);
  return (
    <>
      <List several={several} companies={companies} workspaces={workspaces} linked />
      <FoundAnother shown={shown} />
    </>
  );
}
