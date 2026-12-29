import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/reglages");

export default function SettingsPage() {
  return <EntryPage path="/reglages" />;
}
