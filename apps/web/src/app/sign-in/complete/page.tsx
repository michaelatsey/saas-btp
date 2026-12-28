import type { Metadata } from "next";

import { PageColumns, PageFrame, PageHeader } from "@/components/page-layout";
import { PageTitle } from "@/components/page-title";
import { SignInCompletion } from "@/features/access-platform/sign-in-completion";
import { PRODUCT_NAME, STATEMENT } from "@/lib/product";

export const metadata: Metadata = { title: `Connexion en cours - ${PRODUCT_NAME}` };

export default function SignInCompletePage() {
  return (
    <PageFrame>
      <PageHeader />
      <PageColumns sentence={STATEMENT.invitation}>
        <PageTitle step="Identification">Connexion en cours</PageTitle>
        <SignInCompletion />
      </PageColumns>
    </PageFrame>
  );
}
