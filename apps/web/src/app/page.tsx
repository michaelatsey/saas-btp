import { PageFrame } from "@/components/page-layout";
import { AccountPage } from "@/features/access-platform/account-page";
import { ReadAgain } from "@/features/access-platform/read-again";
import { SessionEnded } from "@/features/access-platform/session-ended";
import { CompanyHome } from "@/features/found-company/company-home";
import { CompanySentence } from "@/features/found-company/company-sentence";
import { ServiceStatus } from "@/features/service-status/service-status";

export default function Home() {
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
    <PageFrame foot={<ServiceStatus />}>
      <AccountPage sentence={<CompanySentence />}>
        <CompanyHome sessionEnded={sessionEnded} />
      </AccountPage>
    </PageFrame>
  );
}
