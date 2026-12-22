import { CircleCheck, LoaderCircle, UserRound } from "lucide-react";
import { Suspense } from "react";

import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { readSignInState } from "@/server/data/access-platform";

import { ReadAgain } from "./read-again";
import { SessionActions } from "./session-actions";
import { SignInButton } from "./sign-in-button";
import { SignInMessage } from "./sign-in-message";

const PILL = "inline-flex items-center gap-2 self-start rounded-lg px-3 py-2 text-base font-semibold";

/** Whether the person is signed in, the ways to end their sessions when they are, and to sign in when they are not. */
async function SignInState() {
  const state = await readSignInState();
  if (state === "unknown") {
    return (
      <>
        <SignInStatePending />
        <ReadAgain />
      </>
    );
  }
  return (
    <div className="flex flex-col gap-3" data-sign-in-state={state}>
      {state === "signed-in" && (
        <p className={`${PILL} bg-success text-success-foreground`}>
          <CircleCheck aria-hidden="true" data-status-icon="" className="size-6" />
          Connecté
        </p>
      )}
      {state === "signed-out" && (
        <p className={`${PILL} bg-muted text-foreground`}>
          <UserRound aria-hidden="true" data-status-icon="" className="size-6" />
          Non connecté
        </p>
      )}
      {state === "ended" && <SignInMessage>Votre session est terminée. Connectez-vous à nouveau.</SignInMessage>}
      {state === "unavailable" && <SignInMessage>Votre compte ne peut pas être lu. Réessayez dans un instant.</SignInMessage>}
      <SessionActions state={state} />
      {(state === "signed-out" || state === "ended") && <SignInButton variant="outline" />}
    </div>
  );
}

function SignInStatePending() {
  return (
    <p className={`${PILL} bg-muted text-foreground`}>
      <LoaderCircle aria-hidden="true" className="size-6 animate-spin" />
      Lecture en cours
    </p>
  );
}

export function SignInStateCard() {
  return (
    <Card>
      <CardHeader>
        <CardTitle>
          <h2 className="text-xl font-semibold">Votre compte</h2>
        </CardTitle>
      </CardHeader>
      <CardContent className="flex flex-col">
        <Suspense fallback={<SignInStatePending />}>
          <SignInState />
        </Suspense>
      </CardContent>
    </Card>
  );
}
