import { Suspense } from "react";

import { FreshNames } from "@/components/fresh-names";
import { AccountPage, AccountPending } from "@/features/access-platform/account-page";
import { CompanyChoice } from "@/features/example/company-choice";
import { ExampleLayout } from "@/features/example/example-layout";
import { SitePlace } from "@/features/example/site-choice";

/**
 * The example company, in the product's layout, for a signed-in person. Nothing here asks the API anything: neither the
 * person's own company nor the service's state is read. The address is known on a request only, hence `Suspense`.
 */
export default function ExampleRootLayout({ children }: LayoutProps<"/">) {
  const places = (
    <>
      <CompanyChoice />
      <SitePlace />
    </>
  );
  return (
    <Suspense fallback={<AccountPending />}>
      <FreshNames>
        <ExampleLayout>
          <AccountPage company={places}>{children}</AccountPage>
        </ExampleLayout>
      </FreshNames>
    </Suspense>
  );
}
