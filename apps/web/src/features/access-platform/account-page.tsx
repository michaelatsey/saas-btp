import { type ReactNode, Suspense } from "react";

import { PageColumns, PageHeader } from "@/components/page-layout";
import { PageTitle } from "@/components/page-title";
import { RefreshButton } from "@/components/refresh-button";
import { StatusBadge } from "@/components/status-badge";
import { StatusMessage } from "@/components/status-message";
import { STATEMENT } from "@/lib/product";
import { readSignInState } from "@/server/data/access-platform";

import { ReadAgain } from "./read-again";
import { SessionActions } from "./session-actions";
import { SessionEnded } from "./session-ended";
import { SignInButton } from "./sign-in-button";

/**
 * The header with the person's account, and what the page is for them: `children`, and `sentence` in the
 * statement, when they are signed in, rendered in no other state, so nothing is read for a person who is
 * not. A person whose account cannot be read may have a company: nothing suggests that they have none.
 */
async function Account({ sentence, children }: { sentence: ReactNode; children: ReactNode }) {
  const state = await readSignInState();
  if (state === "unknown") {
    return (
      <>
        <AccountPending />
        <ReadAgain />
      </>
    );
  }
  return (
    <div className="flex flex-1 flex-col" data-sign-in-state={state}>
      <SessionActions state={state} />
      <PageColumns sentence={state === "signed-in" ? sentence : state === "unavailable" ? STATEMENT.company : STATEMENT.invitation}>
        {state === "signed-in" && children}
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
      </PageColumns>
    </div>
  );
}

function AccountPending() {
  return (
    <>
      <PageHeader />
      <PageColumns>
        <StatusBadge status="waiting">Lecture en cours</StatusBadge>
      </PageColumns>
    </>
  );
}

export function AccountPage({ sentence, children }: { sentence: ReactNode; children: ReactNode }) {
  return (
    <Suspense fallback={<AccountPending />}>
      <Account sentence={sentence}>{children}</Account>
    </Suspense>
  );
}
