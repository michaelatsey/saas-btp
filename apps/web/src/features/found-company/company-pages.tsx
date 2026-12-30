"use client";

import Link from "next/link";

import { useReadAgain } from "@/components/fresh-names";
import { KeptPlace } from "@/components/kept-place";
import { MENU } from "@/components/menu-entries";
import { ShownText } from "@/components/shown-text";
import { StatusBadge } from "@/components/status-badge";
import { buttonVariants } from "@/components/ui/button";
import type { Workspace } from "@/server/data/found-company";

import { useWorkspaces } from "./workspaces-context";

function Waiting() {
  const { unreachable } = useReadAgain();
  return unreachable ? (
    <p>La connexion manque. Cette page sera relue dès son retour.</p>
  ) : (
    <StatusBadge status="waiting">Lecture en cours</StatusBadge>
  );
}

/** The word « espace » is for telling several apart: a person who has one reads the names alone. */
function List({ workspaces, several }: { workspaces?: Workspace[]; several: boolean }) {
  return (
    <KeptPlace className="max-w-xl" waiting={<Waiting />}>
      {workspaces && (
        <ul className="divide-y divide-divider border-y border-divider">
          {workspaces.map(({ name, company }, index) => (
            <li key={index} className="py-4 wrap-anywhere">
              <p className="font-semibold">
                <ShownText>{company ?? name}</ShownText>
              </p>
              {company !== undefined && (several || company !== name) && (
                <p>
                  <ShownText>{several ? `Espace de travail : ${name}` : name}</ShownText>
                </p>
              )}
            </li>
          ))}
        </ul>
      )}
    </KeptPlace>
  );
}

/** « Vue d'ensemble »: with several workspaces, all of them, none chosen for the person. */
export function HomeContent({ path }: { path: string }) {
  const { several, workspaces } = useWorkspaces(path);
  return (
    <>
      {several && <List several workspaces={workspaces} />}
      <NoSite />
    </>
  );
}

/** What a company's first page holds while it has no site. No name is in it: the founding page shows it too (`./seen-product.tsx`). */
export function NoSite() {
  return (
    <>
      <div className="flex max-w-xl flex-col gap-1">
        <p className="font-semibold">Aucun chantier pour le moment.</p>
        <p>Vos chantiers et vos contrôles sécurité s&apos;afficheront ici.</p>
      </div>
      {/* A link with the look of `Button`, as in the site header. */}
      <div>
        <Link href={MENU.example.path} prefetch={false} data-slot="button" className={buttonVariants({ variant: "outline" })}>
          <MENU.example.Icon aria-hidden="true" data-icon="inline-start" />
          {MENU.example.label}
        </Link>
      </div>
    </>
  );
}

/** « Mes entreprises »: every company and workspace the person can enter. */
export function CompaniesContent({ path }: { path: string }) {
  return <List {...useWorkspaces(path)} />;
}
