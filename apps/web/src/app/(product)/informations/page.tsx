import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/informations");

export default function InformationPage() {
  return <EntryPage path="/informations" />;
}
