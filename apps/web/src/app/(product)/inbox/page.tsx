import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/inbox");

export default function InboxPage() {
  return <EntryPage path="/inbox" />;
}
