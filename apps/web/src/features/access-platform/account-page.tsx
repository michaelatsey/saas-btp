import { type ReactNode, Suspense } from "react";

import { PageColumns, PageHeader, PageTitle } from "@/components/page-layout";
import { RefreshButton } from "@/components/refresh-button";
import { StatusBadge } from "@/components/status-badge";
import { StatusMessage } from "@/components/status-message";
import { readSignInState, type SignInState } from "@/server/data/access-platform";

import { ReadAgain } from "./read-again";
import { SessionActions } from "./session-actions";
import { SessionEnded } from "./session-ended";
import { SignInButton } from "./sign-in-button";

/**
 * The header with the person's account, and what the page is for them: `children` when they are signed
 * in, rendered in no other state, so nothing is read for a person who is not.
 */
async function Account({ children }: { children: ReactNode }) {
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
      <PageHeader status={<AccountStatus state={state} />}>
        <div className="flex flex-col gap-3 lg:contents">
          <SessionActions state={state} />
        </div>
      </PageHeader>
      <PageColumns introduces={state === "signed-out"}>
        {state === "signed-in" && children}
        {state === "signed-out" && (
          <>
            <PageTitle>Bienvenue</PageTitle>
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
            <PageTitle>Votre compte</PageTitle>
            <StatusMessage>Votre compte ne peut pas être lu. Réessayez dans un instant.</StatusMessage>
            <RefreshButton>Réessayer</RefreshButton>
          </>
        )}
      </PageColumns>
    </div>
  );
}

function AccountStatus({ state }: { state: SignInState }) {
  if (state === "unavailable") return null;
  return state === "signed-in" ? <StatusBadge status="success">Connecté</StatusBadge> : <StatusBadge status="neutral">Non connecté</StatusBadge>;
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

export function AccountPage({ children }: { children: ReactNode }) {
  return (
    <Suspense fallback={<AccountPending />}>
      <Account>{children}</Account>
    </Suspense>
  );
}
