import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/parametres");

export default function SettingsPage() {
  return <EntryPage path="/parametres" />;
}
