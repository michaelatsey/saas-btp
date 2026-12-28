import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/membres");

export default function MembersPage() {
  return <EntryPage path="/membres" />;
}
