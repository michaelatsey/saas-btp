import { entryMetadata } from "@/components/entry-page";
import { CompanyPage } from "@/features/found-company/company-page";

const PATH = "/companies/[companyId]/safety/briefings";

export const generateMetadata = () => entryMetadata(PATH);

export default function BriefingsPage({ params }: PageProps<typeof PATH>) {
  return <CompanyPage path={PATH} params={params} />;
}
