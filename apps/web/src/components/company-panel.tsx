"use client";

import { Menu } from "@base-ui/react/menu";
import { Check, Plus } from "lucide-react";
import Link from "next/link";
import { type ComponentProps, type KeyboardEvent, type ReactNode, useCallback, useEffect, useId, useLayoutEffect, useRef, useState } from "react";

import { type CompanyLabel, apartOf } from "@/lib/company-label";
import { initialsOf } from "@/lib/initials";

import { COMPANIES, CompanySquare } from "./company-place";
import type { CompanySearch } from "./company-search";
import { useSeenBottom } from "./hooks/use-seen-bottom";
import { WHILE_INSIDE_MENU } from "./outside-menu";
import { useSidebar } from "./ui/sidebar";

/** Beyond this many companies, the panel has a search. */
const WITHOUT_SEARCH = 6;
/** Beyond this many, the list scrolls. */
const WITHOUT_SCROLL = 8;

/** From the edges of a phone's screen, and the width everywhere else, in pixels. */
const APART = 8;
const WIDTH = 300;

/** One company of the panel. Without `label`, its name may not be shown now: it keeps its place, and takes no press. */
export type PanelCompany = { id: string; href: string; label?: CompanyLabel };

type Parts = {
  /** What ties the panel to its button, which outlives it. */
  handle: ReturnType<typeof Menu.createHandle>;
  /** Undefined while nothing was read. */
  companies?: PanelCompany[];
  /** The identifier of the company the person is in. */
  present?: string;
  /** The address of the page, when it is « Mes entreprises ». */
  path: string;
  /** Whether names may be shown now. */
  fresh: boolean;
  /** What is said in the place of the companies. */
  note?: string;
  /** The link to found another company, given the companies that the panel names. */
  founding: (named: string[]) => Pick<ComponentProps<typeof Link>, "href" | "onNavigate">;
  onChosen: () => void;
};

// For the mouse, the ground alone; for the keyboard, a ring too (ADR-ARCH-093 decision 2). With a search the focus stays
// in its field: the entry reached is then told by `data-highlighted`, and by the last thing used.
const RING = "data-highlighted:ring-2 data-highlighted:ring-ring data-highlighted:ring-inset";
const ENTRY =
  "flex min-h-10 items-center gap-2.5 rounded-md px-2 py-1.5 text-sm outline-none select-none data-highlighted:bg-muted max-md:min-h-12 [&_svg]:size-4 [&_svg]:shrink-0";

/** Whatever the case, the accents and the white space. */
const plain = (text: string) => text.normalize("NFD").replace(/\p{M}/gu, "").toLowerCase().replace(/\s+/g, " ").replace(/’/g, "'");
const holds = (text: string, asked: string) => plain(text).includes(plain(asked));

/** What a screen reader hears of a search. */
const counted = (found: number) => (found === 1 ? "1 entreprise trouvée" : `${found} entreprises trouvées`);
const inAll = (count: number) => `${count} entreprises`;

function Entry({ company: { id, href, label }, present, onChosen, className: entry }: { company: PanelCompany; present: boolean; className: string; onChosen: () => void }) {
  const apart = label && apartOf(label);
  return (
    <Menu.LinkItem
      // The same link with its name and without it, so that the focus stays.
      closeOnClick={label !== undefined}
      data-company={id}
      aria-current={present ? "true" : undefined}
      aria-disabled={label ? undefined : true}
      aria-label={label ? undefined : "Entreprise"}
      onClick={label ? onChosen : (event) => event.preventDefault()}
      render={<Link href={href} />}
      className={entry}
    >
      <CompanySquare>{label && <span data-company-initials="">{initialsOf(label.name)}</span>}</CompanySquare>
      <span className="min-w-0 flex-1 leading-tight wrap-anywhere">
        {label?.name}
        {/* The space is read, not drawn. */}
        {apart && <span className="block text-[12.5px] text-muted-foreground"> {apart}</span>}
      </span>
      {present && <Check aria-hidden="true" />}
    </Menu.LinkItem>
  );
}

/** What the company's place opens: the person's companies, each at its own address, then what concerns them all. */
export function CompanyPanel({ handle, companies, present, path, fresh, note, founding, onChosen }: Parts) {
  const { isMobile } = useSidebar();
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState("");
  const [keys, setKeys] = useState(false);
  const list = useRef<HTMLDivElement>(null);

  // The companies last read decide of the search, the panel open or not. Withheld names change nothing: the same companies wait.
  const many = companies && companies.length > WITHOUT_SEARCH;
  const [Searched, setSearch] = useState<typeof CompanySearch>();
  useEffect(() => {
    // Without it, the panel still has every company; it is asked for again when the panel opens.
    if (many && !Searched) void import("./company-search").then(({ CompanySearch: loaded }) => setSearch(() => loaded), () => undefined);
  }, [many, Searched, open]);
  const known = many && !Searched ? undefined : many;
  const [searched, setSearched] = useState<boolean>();
  if (known !== undefined && known !== searched) setSearched(known);

  // What was typed may be a name: it goes with the names.
  const [shown, setShown] = useState(fresh);
  if (shown !== fresh) {
    setShown(fresh);
    if (!fresh) setQuery("");
  }

  const asked = query.trim();
  const found = (companies ?? []).filter(({ label }) => !label || asked === "" || holds(`${label.name} ${apartOf(label) ?? ""}`, asked));
  const searching = fresh && companies !== undefined && asked !== "";
  const named = found.flatMap(({ id, label }) => (label ? [id] : []));
  const said = note ?? (searching ? (found.length === 0 ? "Aucune entreprise trouvée." : counted(found.length)) : searched && fresh ? inAll(found.length) : undefined);
  const saidId = useId();

  // The entry that had the focus may be of a company that is no longer there.
  const ids = companies?.map(({ id }) => id).join();
  useLayoutEffect(() => {
    if (open && document.activeElement === document.body) list.current?.focus({ preventScroll: true });
  }, [open, ids]);

  // A panel that gains or loses its search is another one for Base UI, which hands the focus back to the button.
  const field = useRef<HTMLInputElement>(null);
  const takeFocus = useCallback((input: HTMLInputElement | null) => {
    field.current = input;
    input?.focus({ preventScroll: true });
  }, []);
  useEffect(() => {
    if (!open || searched === undefined) return;
    const frame = requestAnimationFrame(() => {
      if (!document.activeElement?.closest("[data-company-panel]")) (field.current ?? list.current)?.focus({ preventScroll: true });
    });
    return () => cancelAnimationFrame(frame);
  }, [open, searched]);

  const seen = useSeenBottom(open && isMobile);
  const entry = keys ? `${ENTRY} ${RING}` : ENTRY;
  const byKeys = (event: KeyboardEvent) => setKeys(!event.metaKey && !event.ctrlKey);

  const root = (input?: ReactNode) => (
    <Menu.Root
      handle={handle}
      open={open}
      onOpenChange={(next, { event }) => {
        setOpen(next);
        // A press made by a key is a click that no pointer counts.
        if (next) setKeys("key" in event || ("detail" in event && event.detail === 0));
      }}
    >
      <Menu.Portal>
        {isMobile && <Menu.Backdrop className={`fixed inset-0 z-50 bg-foreground/40 dark:bg-background/70 ${WHILE_INSIDE_MENU}`} />}
        <Menu.Positioner
          side="bottom"
          align="start"
          sideOffset={4}
          // On a phone, at the bottom of what is seen, whatever Base UI found.
          style={isMobile ? { position: "fixed", inset: `auto ${APART}px ${seen.bottom + APART}px`, width: "auto", transform: "none" } : undefined}
          className={`isolate z-50 outline-none ${WHILE_INSIDE_MENU}`}
        >
          <Menu.Popup
            data-company-panel=""
            style={isMobile ? { maxHeight: seen.height - 2 * APART } : { maxHeight: "var(--available-height)", maxWidth: "var(--available-width)", width: WIDTH }}
            onKeyDownCapture={byKeys}
            onPointerMove={() => setKeys(false)}
            onPointerDown={() => setKeys(false)}
            className="flex flex-col rounded-[12px] border border-border bg-card p-1.5 text-card-foreground shadow-lg outline-none data-open:animate-in data-open:fade-in-0 motion-reduce:animate-none"
          >
            {input}
            {/* Beside the list, which holds entries alone; there before its words, or a screen reader says nothing. */}
            <p id={saidId} role="status" className={note || (searching && found.length === 0) ? "shrink-0 px-2 py-2 text-sm" : "sr-only"}>
              {said}
            </p>
            <Menu.List ref={list} aria-label={COMPANIES.label} className="flex min-h-0 flex-col outline-none">
              {found.length > 0 && (
                <Menu.Group data-companies="" aria-label="Entreprises" style={{ maxHeight: found.length > WITHOUT_SCROLL ? WITHOUT_SCROLL * (isMobile ? 48 : 42) : undefined }} className="min-h-12 overflow-y-auto">
                  {found.map((company) => (
                    <Entry key={company.id} company={company} present={company.id === present} className={entry} onChosen={onChosen} />
                  ))}
                </Menu.Group>
              )}
              <Menu.Separator className="my-1.5 h-px shrink-0 bg-border" />
              <Menu.Group className="shrink-0">
                <Menu.LinkItem closeOnClick onClick={onChosen} aria-current={path === COMPANIES.path ? "page" : undefined} render={<Link href={COMPANIES.path} prefetch={false} />} className={entry}>
                  <COMPANIES.Icon aria-hidden="true" />
                  {COMPANIES.label}
                </Menu.LinkItem>
                <Menu.LinkItem closeOnClick onClick={onChosen} render={<Link {...founding(named)} prefetch={false} />} className={entry}>
                  <Plus aria-hidden="true" />
                  Créer une autre entreprise
                </Menu.LinkItem>
              </Menu.Group>
            </Menu.List>
          </Menu.Popup>
        </Menu.Positioner>
      </Menu.Portal>
    </Menu.Root>
  );
  if (!searched || !Searched) return root();
  return (
    <Searched saidBy={saidId} query={query} onQuery={setQuery} field={takeFocus} highlight={searching && found.length > 0}>
      {root}
    </Searched>
  );
}

/** The button that opens the panel, apart from it: it keeps the focus whatever becomes of the panel. */
export function PanelButton({ handle, render }: { handle: Parts["handle"]; render: ComponentProps<typeof Menu.Trigger>["render"] & ReactNode }) {
  return <Menu.Trigger handle={handle} render={render} />;
}
