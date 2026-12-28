import type { Metadata } from "next";

import { PageColumns, PageFrame, PageHeader } from "@/components/page-layout";
import { PageTitle } from "@/components/page-title";
import { SignInStart } from "@/features/access-platform/sign-in-start";
import { PRODUCT_NAME, STATEMENT } from "@/lib/product";

export const metadata: Metadata = { title: `Se connecter - ${PRODUCT_NAME}` };

export default function SignInPage({ searchParams }: PageProps<"/sign-in">) {
  return (
    <PageFrame>
      <PageHeader />
      <PageColumns sentence={STATEMENT.invitation}>
        <PageTitle step="Identification">Se connecter</PageTitle>
        <SignInStart searchParams={searchParams} />
      </PageColumns>
    </PageFrame>
  );
}
