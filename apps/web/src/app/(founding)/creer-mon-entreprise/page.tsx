import type { Metadata } from "next";

import { FoundingAccount } from "@/features/access-platform/founding-account";
import { AccountLine, SeenAccount, SessionMessage, SignOutButton } from "@/features/access-platform/founding-session";
import { SessionEnded } from "@/features/access-platform/session-ended";
import { FoundingGate } from "@/features/found-company/founding-gate";
import { FoundingPage } from "@/features/found-company/founding-page";
import { PRODUCT_NAME } from "@/lib/product";

export const metadata: Metadata = { title: `Créer votre entreprise - ${PRODUCT_NAME}` };

export default function CreateCompanyPage() {
  return (
    <FoundingGate>
      <FoundingAccount>
        <FoundingPage
          signOut={<SignOutButton />}
          account={<AccountLine />}
          message={<SessionMessage />}
          seenAccount={<SeenAccount />}
          sessionEnded={<SessionEnded />}
        />
      </FoundingAccount>
    </FoundingGate>
  );
}
