import { cookies } from "next/headers";
import { type ReactNode, Suspense } from "react";

import { ReadFor } from "@/components/fresh-names";
import { PageColumns, PageFrame, PageHeader } from "@/components/page-layout";
import { PageTitle } from "@/components/page-title";
import { RefreshButton } from "@/components/refresh-button";
import { StatusBadge } from "@/components/status-badge";
import { StatusMessage } from "@/components/status-message";
import { readPageNumber, readSignInState, type SignInState } from "@/server/data/access-platform";
import { readCompanyIds } from "@/server/data/found-company";

import { AccountFrame } from "./account-frame";
import { SessionEnded } from "./session-ended";
import { SignInButton } from "./sign-in-button";

/** What the page is for a person who is not signed in, or whose account cannot be read. */
export function NotSignedIn({ state }: { state: SignInState }) {
  return (
    <>
      {state === "signed-out" && (
        <>
          <PageTitle step="Accueil">Bienvenue</PageTitle>
          <p>
            Pour les entreprises du bâtiment et des travaux publics : ce qui est constaté sur un chantier, ce qu&apos;il faut corriger, et qui
            s&apos;en charge.
          </p>
          <SignInButton />
        </>
      )}
      {state === "ended" && <SessionEnded />}
      {state === "unavailable" && (
        <>
          <PageTitle step="Accueil">Votre compte</PageTitle>
          <StatusMessage>Votre compte ne peut pas être lu. Réessayez dans un instant.</StatusMessage>
          <RefreshButton>Réessayer</RefreshButton>
        </>
      )}
    </>
  );
}

type Parts = { company: ReactNode; companyOfPage: ReactNode; service: ReactNode; children: ReactNode };

/**
 * The layout with the person's account, and what the page is for them: `children`, `company` in the menu, `companyOfPage` in the header,
 * when they are signed in, rendered in no other state, so nothing is read for a person who is not. A person
 * whose account cannot be read may have a company: nothing suggests that they have none.
 */
async function Account({ company, companyOfPage, service, children }: Parts) {
  const state = await readSignInState();
  // The page is read again as soon as it opens, by a request of this site's, which carries the session's cookie.
  if (state === "unknown") return <AccountPending />;
  // The cookie in which shadcn/ui's sidebar keeps whether it is folded away.
  const menuOpen = (await cookies()).get("sidebar_state")?.value !== "false";
  // Not awaited: the frame is there first, and its links come with the read (ADR-ARCH-098 section 8).
  const companies = state === "signed-in" ? readCompanyIds() : Promise.resolve(undefined);
  return (
    <AccountFrame state={state} menuOpen={menuOpen} companies={companies} company={state === "signed-in" && company} companyOfPage={state === "signed-in" && companyOfPage} service={service}>
      <ReadFor number={await readPageNumber()} />
      {state === "signed-in" && children}
      <NotSignedIn state={state} />
    </AccountFrame>
  );
}

/** Before anything is known of the person: neither the menu nor the statement, which are not for everyone. */
export function AccountPending() {
  return (
    <PageFrame>
      <PageHeader />
      <PageColumns inProduct>
        <StatusBadge status="waiting">Lecture en cours</StatusBadge>
      </PageColumns>
    </PageFrame>
  );
}

export function AccountPage({ children, ...parts }: Parts) {
  return (
    <Suspense fallback={<AccountPending />}>
      <Account {...parts}>{children}</Account>
    </Suspense>
  );
}
