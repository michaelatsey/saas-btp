import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/chantiers");

export default function SitesPage() {
  return <EntryPage path="/chantiers" />;
}
