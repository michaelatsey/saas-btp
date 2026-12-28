import { PageTitle } from "@/components/page-layout";
import { StatusMessage } from "@/components/status-message";

import { SignInButton } from "./sign-in-button";

/** The person was signed in and is no longer: what happened, and the way to sign in again. */
export function SessionEnded() {
  return (
    <>
      <PageTitle>Connexion</PageTitle>
      <StatusMessage>Votre session est terminée. Connectez-vous à nouveau.</StatusMessage>
      <SignInButton />
    </>
  );
}
