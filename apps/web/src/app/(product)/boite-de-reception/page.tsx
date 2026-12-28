import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/boite-de-reception");

export default function InboxPage() {
  return <EntryPage path="/boite-de-reception" />;
}
