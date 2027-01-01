import { entryMetadata } from "@/components/entry-page";
import { CompanyPage } from "@/features/found-company/company-page";

const PATH = "/companies/[companyId]/sites";

export const generateMetadata = () => entryMetadata(PATH);

export default function SitesPage({ params }: PageProps<typeof PATH>) {
  return <CompanyPage path={PATH} params={params} />;
}
