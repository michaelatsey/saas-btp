import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/langue");

export default function LanguagePage() {
  return <EntryPage path="/langue" />;
}
