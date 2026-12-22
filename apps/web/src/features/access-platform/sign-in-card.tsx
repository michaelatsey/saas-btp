import { Suspense } from "react";

import { Card, CardContent } from "@/components/ui/card";

import { SignInButton } from "./sign-in-button";
import { SignInMessage } from "./sign-in-message";

type SearchParams = Promise<Record<string, string | string[] | undefined>>;

/** A sign-in that did not end, whatever the reason: the BFF's callback sends the person here. */
async function SignInIssue({ searchParams }: { searchParams: SearchParams }) {
  const { issue } = await searchParams;
  return issue === "failed" ? <SignInMessage>La connexion n&apos;a pas abouti. Réessayez.</SignInMessage> : null;
}

export function SignInCard({ searchParams }: { searchParams: SearchParams }) {
  return (
    <Card>
      <CardContent className="flex flex-col gap-4">
        <Suspense>
          <SignInIssue searchParams={searchParams} />
        </Suspense>
        <p className="text-base">Vous allez saisir votre numéro de téléphone ou votre adresse e-mail, puis le code reçu.</p>
        <SignInButton />
      </CardContent>
    </Card>
  );
}
