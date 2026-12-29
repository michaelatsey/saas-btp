import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/preferences");

export default function PreferencesPage() {
  return <EntryPage path="/preferences" />;
}
