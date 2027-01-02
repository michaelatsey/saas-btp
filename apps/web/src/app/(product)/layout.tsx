import { Suspense } from "react";

import { FreshNames } from "@/components/fresh-names";
import { AccountPage, AccountPending } from "@/features/access-platform/account-page";
import { ReadAgain } from "@/features/access-platform/read-again";
import { SessionEnded } from "@/features/access-platform/session-ended";
import { CompanyHome } from "@/features/found-company/company-home";
import { CompanyName, CompanyOfPage } from "@/features/found-company/company-name";
import { ServiceStatus } from "@/features/service-status/service-status";

/** The pages of the menu, the first page included: who sees the menu is decided here, for all of them. */
export default function ProductLayout({ children }: LayoutProps<"/">) {
  // The company's read may be the first to learn that the session is over: the page is then read again,
  // once. After a refused refresh its header says so too. When the API alone refuses the token, the web
  // application still holds the session: the header keeps the way to close it.
  const sessionEnded = (
    <>
      <SessionEnded />
      <ReadAgain />
    </>
  );
  return (
    // The address of a company's page is not known when it is built: what reads it waits here, or the build fails
    // (ADR-ARCH-098 section 8).
    <Suspense fallback={<AccountPending />}>
      <FreshNames>
        <AccountPage company={<CompanyName />} companyOfPage={<CompanyOfPage />} service={<ServiceStatus />}>
          <CompanyHome sessionEnded={sessionEnded}>{children}</CompanyHome>
        </AccountPage>
      </FreshNames>
    </Suspense>
  );
}
