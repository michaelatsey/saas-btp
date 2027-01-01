import { entryMetadata } from "@/components/entry-page";
import { CompanyPage } from "@/features/found-company/company-page";

const PATH = "/companies/[companyId]/documents";

export const generateMetadata = () => entryMetadata(PATH);

export default function DocumentsPage({ params }: PageProps<typeof PATH>) {
  return <CompanyPage path={PATH} params={params} />;
}
