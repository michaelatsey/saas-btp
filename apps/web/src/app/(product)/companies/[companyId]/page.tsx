import { entryMetadata } from "@/components/entry-page";
import { CompanyPage } from "@/features/found-company/company-page";
import { CompanyContent } from "@/features/found-company/company-pages";

const PATH = "/companies/[companyId]";

export const generateMetadata = () => entryMetadata(PATH);

export default function OverviewPage({ params }: PageProps<typeof PATH>) {
  return (
    <CompanyPage path={PATH} params={params}>
      {(companyId, workspaces) => <CompanyContent companyId={companyId} workspaces={workspaces} />}
    </CompanyPage>
  );
}
