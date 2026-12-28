import { EntryPage, entryMetadata } from "@/components/entry-page";
import { CompaniesContent } from "@/features/found-company/company-pages";

export const generateMetadata = () => entryMetadata("/mes-entreprises");

export default function CompaniesPage() {
  return (
    <EntryPage path="/mes-entreprises">
      <CompaniesContent path="/mes-entreprises" />
    </EntryPage>
  );
}
