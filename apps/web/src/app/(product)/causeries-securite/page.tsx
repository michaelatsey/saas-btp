import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/causeries-securite");

export default function SafetyTalksPage() {
  return <EntryPage path="/causeries-securite" />;
}
