import type { Metadata } from "next";
import { notFound } from "next/navigation";
import type { ReactNode } from "react";

import { PRODUCT_NAME } from "@/lib/product";

import { entryAt, type MenuEntry } from "./menu-entries";
import { StatusBadge } from "./status-badge";

function shownEntry(path: string): MenuEntry {
  return entryAt(path) ?? notFound();
}

/** The document's title of an entry's page: the product's name alone for the first one. */
export function entryMetadata(path: string): Metadata {
  const { label } = shownEntry(path);
  return { title: path === "/" ? PRODUCT_NAME : `${label} - ${PRODUCT_NAME}` };
}

/** The page of an entry of the menu, under the title its layout gives it, made from the list (`menu-entries.ts`), and `children`, what the page does once it is ready. */
export function EntryPage({ path, children }: { path: string; children?: ReactNode }) {
  return <EntryContent entry={shownEntry(path)}>{children}</EntryContent>;
}

/** What the page of an entry says of it, whichever menu it is in. */
export function EntryContent({ entry: { sentence, state, lines }, children }: { entry: MenuEntry; children?: ReactNode }) {
  return (
    <>
      {sentence && <p className="max-w-xl">{sentence}</p>}
      {state === "coming" && (
        <>
          <StatusBadge status="info">En préparation</StatusBadge>
          {lines && <Lines lines={lines} />}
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
