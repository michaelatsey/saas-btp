import { EntryPage, entryMetadata } from "@/components/entry-page";
import { CompaniesContent } from "@/features/found-company/company-pages";

export const generateMetadata = () => entryMetadata("/account/companies");

export default function CompaniesPage() {
  return (
    <EntryPage path="/account/companies">
      <CompaniesContent path="/account/companies" />
    </EntryPage>
  );
}
