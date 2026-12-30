import { type ReactNode, Suspense } from "react";

import { FreshNames, ReadFor } from "@/components/fresh-names";
import { readPageNumber, readSignInState } from "@/server/data/access-platform";

import { AccountPending, NotSignedIn } from "./account-page";
import { FoundingSession } from "./founding-session";

async function Account({ children }: { children: ReactNode }) {
  const state = await readSignInState();
  // The page is read again as soon as it opens, by a request of this site's, which carries the session's cookie.
  if (state === "unknown") return <AccountPending />;
  return (
    <>
      <ReadFor number={await readPageNumber()} />
      <FoundingSession state={state} otherwise={<NotSignedIn state={state} />}>
        {state === "signed-in" && children}
      </FoundingSession>
    </>
  );
}

/** The founding page, `children`, for a signed-in person, whether they have a company or not; the sign-in pages' layout in any other state. */
export function FoundingAccount({ children }: { children: ReactNode }) {
  return (
    <FreshNames>
      <Suspense fallback={<AccountPending />}>
        <Account>{children}</Account>
      </Suspense>
    </FreshNames>
  );
}
