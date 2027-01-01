import { entryMetadata } from "@/components/entry-page";
import { CompanyPage } from "@/features/found-company/company-page";

const PATH = "/companies/[companyId]/settings/subscription";

export const generateMetadata = () => entryMetadata(PATH);

export default function SubscriptionPage({ params }: PageProps<typeof PATH>) {
  return <CompanyPage path={PATH} params={params} />;
}
