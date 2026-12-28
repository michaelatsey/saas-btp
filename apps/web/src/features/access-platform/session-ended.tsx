import { PageTitle } from "@/components/page-title";
import { StatusMessage } from "@/components/status-message";

import { SignInButton } from "./sign-in-button";

/** The person was signed in and is no longer: what happened, and the way to sign in again. */
export function SessionEnded() {
  return (
    // The mark by which the header knows it (./session-actions.tsx).
    <div data-session-ended="" className="contents">
      <PageTitle step="Identification">Connexion</PageTitle>
      <StatusMessage>Votre session est terminée. Connectez-vous à nouveau.</StatusMessage>
      <SignInButton />
    </div>
  );
}
