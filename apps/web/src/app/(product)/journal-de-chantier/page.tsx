import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/journal-de-chantier");

export default function SiteDiaryPage() {
  return <EntryPage path="/journal-de-chantier" />;
}
