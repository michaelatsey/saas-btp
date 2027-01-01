"use client";

import { usePathname } from "next/navigation";
import { type FocusEvent, type ReactNode, useLayoutEffect, useRef, useState } from "react";

import { useIsFresh } from "@/components/fresh-names";
import { KeptPlace } from "@/components/kept-place";
import { OutsideMenu } from "@/components/outside-menu";
import { companyIn } from "@/lib/company-address";

import { Waiting } from "./company-pages";

type Parts = {
  /** The read that found no company. */
  number: number;
  companyPage: ReactNode;
  children: ReactNode;
};

/**
 * For a person who enters no workspace: `children` says so, but at a company's address, whose page answers itself
 * (`./company-page.tsx`): the company is hidden, or theirs without a workspace. As for a name, only a read made since the
 * person arrived or came back says it: they may have a company since, or be another person (BP001-AC-26). Until the first
 * one, the page waits in the product's frame, which the answer then leaves in one image. On a return the invitation comes
 * back with the focus that it had.
 */
export function WithoutCompany({ number, companyPage, children }: Parts) {
  const path = usePathname();
  const present = useIsFresh(number);
  const [answered, setAnswered] = useState(false);
  if (present && !answered) setAnswered(true);
  const content = useRef<HTMLDivElement>(null);
  const onLink = useRef(false);
  useLayoutEffect(() => {
    // Before the title takes it, as it does when nothing has it.
    if (present && onLink.current && document.activeElement === document.body) content.current?.querySelector("a")?.focus({ preventScroll: true });
  }, [present]);
  const note = ({ target }: FocusEvent) => void (onLink.current = target instanceof HTMLAnchorElement);
  if (companyIn(path) !== undefined) return companyPage;
  if (!answered) return <Waiting />;
  return (
    <OutsideMenu>
      <div ref={content} onFocus={note}>
        <KeptPlace className="flex flex-col gap-5" waiting={<Waiting />}>
          {present && children}
        </KeptPlace>
      </div>
    </OutsideMenu>
  );
}
