import type { Metadata } from "next";
import { notFound } from "next/navigation";
import type { ReactNode } from "react";

import { PRODUCT_NAME } from "@/lib/product";

import { entryAt, type MenuEntry } from "./menu-entries";
import { PageTitle } from "./page-title";
import { StatusBadge } from "./status-badge";

function shownEntry(path: string): MenuEntry {
  return entryAt(path) ?? notFound();
}

/** The document's title of an entry's page: the product's name alone for the first one. */
export function entryMetadata(path: string): Metadata {
  const { label } = shownEntry(path);
  return { title: path === "/" ? PRODUCT_NAME : `${label} - ${PRODUCT_NAME}` };
}

/** The page of an entry of the menu, made from the list (`menu-entries.ts`), and `children`, what the page does once it is ready. */
export function EntryPage({ path, children }: { path: string; children?: ReactNode }) {
  const { label, sentence, state, lines, groups } = shownEntry(path);
  return (
    <>
      <PageTitle>{label}</PageTitle>
      {sentence && <p className="max-w-xl">{sentence}</p>}
      {state === "coming" && (
        <>
          <StatusBadge status="info">En préparation</StatusBadge>
          {lines && <Lines lines={lines} />}
          {groups && (
            <div className="grid gap-8 lg:grid-cols-2">
              {groups.map((group) => (
                <section key={group.title} aria-label={group.title} className="flex flex-col gap-3">
                  <h2 className="font-heading text-lg font-semibold">{group.title}</h2>
                  <Lines lines={group.lines} />
                </section>
              ))}
            </div>
          )}
        </>
      )}
      {children}
    </>
  );
}

function Lines({ lines }: { lines: string[] }) {
  return (
    <ul className="max-w-xl divide-y divide-divider border-y border-divider">
      {lines.map((line) => (
        <li key={line} className="py-3">
          {line}
        </li>
      ))}
    </ul>
  );
}
