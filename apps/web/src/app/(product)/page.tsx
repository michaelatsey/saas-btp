import { EntryPage, entryMetadata } from "@/components/entry-page";
import { HomeContent } from "@/features/found-company/company-pages";

export const generateMetadata = () => entryMetadata("/");

export default function HomePage() {
  return (
    <EntryPage path="/">
      <HomeContent path="/" />
    </EntryPage>
  );
}
