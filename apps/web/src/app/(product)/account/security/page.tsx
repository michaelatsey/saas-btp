import { EntryPage, entryMetadata } from "@/components/entry-page";

export const generateMetadata = () => entryMetadata("/account/security");

export default function SecurityPage() {
  return <EntryPage path="/account/security" />;
}
