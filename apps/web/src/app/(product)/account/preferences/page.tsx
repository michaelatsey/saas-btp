import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/account/preferences");

export default function PreferencesPage() {
  return <EntryPage path="/account/preferences" />;
}
