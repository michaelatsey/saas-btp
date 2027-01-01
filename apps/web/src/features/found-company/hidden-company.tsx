import Link from "next/link";

import { OutsideMenu } from "@/components/outside-menu";
import { PageTitle } from "@/components/page-title";
import { buttonVariants } from "@/components/ui/button";

/**
 * A company that is not the person's, does not exist or is malformed: one answer, so that nothing tells them apart
 * (ADR-ARCH-098 section 6). `alone`: the person enters no workspace, and has no menu; the page then has its own title.
 */
export function HiddenCompany({ alone }: { alone: boolean }) {
  const answer = (
    <div className="flex max-w-sm flex-col items-start gap-5">
      <PageTitle level={alone ? "h1" : "h2"}>Cette page n&apos;existe pas, ou vous n&apos;y avez pas accès</PageTitle>
      <Link href="/" data-slot="button" className={buttonVariants({ variant: alone ? "default" : "outline", size: "lg" })}>
        Revenir à l&apos;accueil
      </Link>
    </div>
  );
  return alone ? <OutsideMenu>{answer}</OutsideMenu> : answer;
}
